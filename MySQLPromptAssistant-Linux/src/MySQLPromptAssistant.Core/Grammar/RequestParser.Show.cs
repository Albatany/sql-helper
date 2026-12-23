using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.Grammar;

/// <summary>What to show: columns, aggregates and rankings.</summary>
internal sealed partial class RequestParser
{
    private bool ParseItem()
    {
        if (ParseAggregate() is { } aggregate)
        {
            _draft.Items.Add(new(aggregate, ParseAlias()));
            return true;
        }
        if (Current.Columns.Count > 0)
        {
            ParseSelectedColumn();
            return true;
        }
        if (Current.Tables.Count > 0)
        {
            var star = new Star(TakeTable().Name);
            // "employee count"
            bool count = Is(Concept.Count) && At(1).Tables.Count == 0 && At(1).Columns.Count == 0 && Accept(Concept.Count);
            _draft.Items.Add(count ? new(new AggregateExpression(AggregateFunction.Count, star), ParseAlias()) : new(star));
            return true;
        }
        return false;
    }

    /// <summary>"minimum and maximum salary", "rata-rata dan total gaji": several functions of one column.</summary>
    private bool ParseSharedColumn()
    {
        var words = new List<int>();
        int next = 0;
        while (At(next).Concept is Concept.High or Concept.Low or Concept.Avg or Concept.Sum)
        {
            words.Add(_pos + next++);
            if (At(next).Concept != Concept.And && At(next).Symbol != ",")
                break;
            next++;
            if (At(next).Concept == Concept.And)
                next++;
        }
        while (At(next).Concept is Concept.Noise or Concept.From)
            next++;
        if (words.Count < 2 || At(next).Columns.Count == 0)
            return false;
        int column = _pos + next, end = 0;
        foreach (int word in words)
        {
            _pos = column - 1;
            // Read each function as if it stood directly before the column.
            var saved = _lexemes[_pos];
            _lexemes[_pos] = _lexemes[word];
            _draft.Items.Add(new(ParseAggregate()!));
            end = _pos;
            _lexemes[column - 1] = saved;
        }
        _pos = end;
        _separated = false;
        return true;
    }

    /// <summary>
    /// A column called total makes "total pesanan" ambiguous. Per customer or per month it is the sum; on its own it is that column.
    /// </summary>
    private Expression Totalled(Lexeme lexeme, ColumnRef column, bool question = false)
    {
        var info = Info(column);
        if (info.Kind != ColumnKind.Numeric || !entities.HasWord(info, "total", "amount") || lexeme.Columns.All(c => c.TableFirst))
            return column;
        bool named = lexeme.Columns.Any(c => c.WithTable);
        if (question || _lexemes.Any(l => l.Concept == Concept.GroupBy) || named && schema.Keys(column.Table, _draft.From).Count > 0)
        {
            Notes.Add(new($"'{lexeme.Text}' dibaca sebagai jumlah semua nilai {column.Column} (SUM). Untuk banyaknya baris, tulis 'banyaknya {column.Table}'.",
                $"'{lexeme.Text}' is read as the sum of all {column.Column} values (SUM). For the number of rows, write 'number of {column.Table}'."));
            return Filtered(new AggregateExpression(AggregateFunction.Sum, column));
        }
        if (named)
            _total = lexeme;
        return column;
    }

    /// <summary>"total pesanan bulan ini" asks for one number, "id dan total pesanan" for the total of every order.</summary>
    private void DecideTotal()
    {
        if (_total is not { } lexeme)
            return;
        if (_draft is { Items: [{ Expression: ColumnRef column }], Limit: null, OrderBy.Count: 0, GroupBy.Count: 0, Distinct: false } && !_followUp)
        {
            _draft.Items = [new(new AggregateExpression(AggregateFunction.Sum, column))];
            Notes.Add(new($"'{lexeme.Text}' dibaca sebagai jumlah semua nilai {column.Column} (SUM). Untuk banyaknya baris, tulis 'banyaknya {column.Table}'.",
                $"'{lexeme.Text}' is read as the sum of all {column.Column} values (SUM). For the number of rows, write 'number of {column.Table}'."));
            return;
        }
        var name = lexeme.Columns.First(c => c.WithTable).Column.Name;
        Notes.Add(new($"'{lexeme.Text}' dibaca sebagai kolom {name}. Untuk menjumlahkannya, tulis 'berapa {lexeme.Text}'.",
            $"'{lexeme.Text}' is read as the column {name}. To add them up, write 'how much is the {lexeme.Text}'."));
    }

    private void ParseSelectedColumn()
    {
        var lexeme = Current;
        var column = ParseColumn()!;
        if (Info(column).Kind == ColumnKind.Text && lexeme.Text.Split(' ')[^1].ToLowerInvariant() is var verb && vocabulary.IsVerb(verb) && verb != "called")
        {
            // "pegawai bernama": listing every name would hide that one was forgotten. "What are departments called" does ask for them all.
            throw new RequestException(DiagnosticCode.MissingValue, $"Nilai untuk {column.Column} belum ditulis.", $"The value for {column.Column} is missing.");
        }
        if (!Is(Concept.High, Concept.Low, Concept.Avg) && Totalled(lexeme, column) is AggregateExpression sum)
        {
            _draft.Items.Add(new(sum, ParseAlias()));
            return;
        }
        if (Is(Concept.High, Concept.Low) && At(1).Number is null)
        {
            bool high = Is(Concept.High);
            _pos++;
            if (_draft.Limit is null)
            {
                _draft.Items.Add(new(new AggregateExpression(high ? AggregateFunction.Max : AggregateFunction.Min, column), ParseAlias()));
                MoreFunctions(column);
                return;
            }
            _draft.OrderBy.Add(new(column, high)); // "5 gaji tertinggi"
        }
        else if (Is(Concept.Avg) && Info(column).Kind == ColumnKind.Numeric)
        {
            _pos++; // "gaji rata-rata"
            _draft.Items.Add(new(new AggregateExpression(AggregateFunction.Avg, column), ParseAlias()));
            MoreFunctions(column);
            return;
        }
        if (Accept(Concept.Distinct))
            _draft.Distinct = true;
        if (_draft.Items.Any(i => i.Expression == column || i.Expression is Star s && s.Table == column.Table))
        {
            if (_followUp)
            {
                throw new RequestException(DiagnosticCode.Ambiguous, $"Kolom {column.Column} sudah ada di query.", $"The column {column.Column} is already in the query.");
            }
            _repeated.Add(column);
            return;
        }
        _draft.Items.Add(new(column, ParseAlias()));
    }

    /// <summary>"gaji tertinggi, terendah, dan rata-rata": more functions of the column that was just named.</summary>
    private void MoreFunctions(ColumnRef column)
    {
        while (AcceptSeparator(() => (Is(Concept.High, Concept.Low) || Is(Concept.Avg) && Info(column).Kind == ColumnKind.Numeric) && At(1).Columns.Count == 0 && At(1).Number is null, Concept.And))
            _draft.Items.Add(new(new AggregateExpression(FunctionOf(_lexemes[_pos++].Concept), column)));
    }

    private static AggregateFunction FunctionOf(Concept? concept) => concept switch
    {
        Concept.Avg => AggregateFunction.Avg,
        Concept.High or Concept.BoundMax => AggregateFunction.Max,
        Concept.Low or Concept.BoundMin => AggregateFunction.Min,
        Concept.Sum => AggregateFunction.Sum,
        _ => AggregateFunction.Count,
    };

    private string? ParseAlias()
    {
        if (!Accept(Concept.As))
            return null;
        if (Current is not ({ IsUnknown: true } or { Quoted: not null } or { IsEntity: true }))
            throw new RequestException(DiagnosticCode.MissingValue, "Nama alias setelah 'sebagai' belum ditulis.", "The alias after 'as' is missing.");
        return _lexemes[_pos++].Text;
    }

    /// <summary>"hitung pegawai" and "berapa pegawai" count rows; "berapa rata-rata gaji" names its own function.</summary>
    private bool ParseCalculate()
    {
        bool question = Current.Text.StartsWith("berapa", StringComparison.OrdinalIgnoreCase) || Current.Text.StartsWith("how", StringComparison.OrdinalIgnoreCase);
        _pos++;
        SkipFiller();
        if (_draft.Items.Count > 0)
            return true; // "gaji tertinggi berapa"
        _countRows = true;
        if (IsTable(Current) && !IsValue(At(1)))
        {
            _draft.Items.Add(new(new AggregateExpression(AggregateFunction.Count, new Star(TakeTable().Name)), ParseAlias()));
            _separated = false;
        }
        else if (Current.Columns.Count > 0 && At(1).Concept is not (Concept.High or Concept.Low or Concept.Avg) && !LooksLikeCondition())
        {
            var lexeme = Current;
            int start = _pos;
            var column = ParseColumn()!;
            var measure = Accept(Concept.Distinct) ? new AggregateExpression(AggregateFunction.Count, column, true) : question ? Totalled(lexeme, column, question) : column;
            if (measure is AggregateExpression)
            {
                _draft.Items.Add(new(measure, ParseAlias()));
                _separated = false;
                return true;
            }
            _pos = start;
            if (!question)
            {
                throw new RequestException(DiagnosticCode.Ambiguous,
                    $"Apa yang dihitung dari {lexeme.Text}? Tulis 'total', 'rata-rata' atau 'banyaknya' {lexeme.Text}.",
                    $"What should be calculated from {lexeme.Text}? Write 'total', 'average' or 'number of' {lexeme.Text}.");
            }
        }
        return true;
    }

    // ---- aggregates ----

    private bool AtAggregate()
    {
        if (Is(Concept.Count, Concept.Jumlah, Concept.Sum, Concept.Avg))
            return true;
        if (!Is(Concept.High, Concept.Low, Concept.BoundMax, Concept.BoundMin))
            return false;
        int next = 1;
        while (At(next).Concept is Concept.Noise or Concept.From)
            next++;
        return At(next).Columns.Count > 0;
    }

    private AggregateExpression? ParseAggregate()
    {
        if (!AtAggregate())
            return null;
        var start = Current;
        var concept = Current.Concept!.Value;
        _pos++;
        bool distinct = false;
        for (bool more = true; more;)
        {
            Skip(Concept.All, Concept.From, Concept.ColumnNoun);
            more = Accept(Concept.Distinct);
            distinct |= more;
        }
        bool counts = concept is Concept.Count or Concept.Jumlah or Concept.Sum;
        if (counts && Accept(Concept.Data))
        {
            Skip(Concept.From);
            // "number of people earning over 5000" counts the people, not their salaries
            if (Current.Columns.Count > 0 && LooksLikeCondition())
                return new(AggregateFunction.Count, new Star(_draft.From));
        }
        // "customers and their number of paid orders"
        Condition? adjective = null;
        if (counts && AtAdjective() && Points(OneTable(At(1)).Name))
        {
            adjective = Described(OneTable(At(1)), Current);
            _pos++;
        }
        // "the total of paid orders": the adjective is read later, as a condition
        if (concept == Concept.Sum && AtAdjective() && TotalOf(OneTable(At(1)), start) is { } sum)
            return sum;
        // "jumlah pegawai": a table name means its rows, even when a column has the same name.
        if (counts && (IsTable(Current) || Current.Tables.Count > 0 && concept == Concept.Count) && !IsValue(At(1)))
        {
            var table = TakeTable();
            // "the total of all orders", when orders has a column called total
            return Filtered(concept == Concept.Sum && TotalOf(table, start) is { } total ? total : new(AggregateFunction.Count, new Star(table.Name)), adjective);
        }
        // "rata-rata nilai", when a nilai has one number only: its skor
        if (IsTable(Current) && Amounts(OneTable(Current).Name) is [var amount])
        {
            var (word, holder) = (Current, OneTable(Current));
            _lexemes[_pos] = Current with { Columns = [new(holder, holder.Find(amount)!, 0)] };
            Notes.Add(new($"'{start.Text} {word.Text}' memakai kolom {amount}.", $"'{start.Text} {word.Text}' uses the column {amount}."));
        }
        if (Current.Columns.Count == 0)
        {
            if (concept is Concept.Count or Concept.Jumlah)
                return new(AggregateFunction.Count, new Star(_draft.From));
            // "... where the average is above 5 million", "yang rata-ratanya ...": the one that is shown
            if (_draft.Items.Select(i => i.Expression).OfType<AggregateExpression>().Where(a => a.Function == FunctionOf(concept)).ToList() is [var shown])
                return shown;
            throw new RequestException(DiagnosticCode.MissingValue, $"Kolom untuk '{start.Text}' belum disebut.", $"Which column is '{start.Text}' for?");
        }

        var column = ParseColumn()!;
        var info = Info(column);
        distinct |= Accept(Concept.Distinct);
        var function = concept == Concept.Jumlah && info.Kind == ColumnKind.Numeric && !schema.IsKey(column.Table, info) && !distinct ? AggregateFunction.Sum : FunctionOf(concept);
        if (concept == Concept.Jumlah && function == AggregateFunction.Sum)
        {
            Notes.Add(new($"'jumlah' dibaca sebagai total nilai {column.Column} (SUM). Untuk banyaknya baris, tulis 'banyaknya data'.",
                $"'jumlah' is read as the total of {column.Column} (SUM). For the number of rows, write 'number of rows'."));
        }
        else if (function == AggregateFunction.Count && !distinct && !info.PrimaryKey && !info.Unique)
        {
            Notes.Add(new($"Semua baris yang {column.Column}-nya terisi dihitung, termasuk nilai yang sama. Untuk nilai yang berbeda saja, tambahkan 'unik'.",
                $"Every row with a {column.Column} is counted, repeated values included. To count each value once, add 'unique'."));
        }
        if (function is AggregateFunction.Sum or AggregateFunction.Avg && info.Kind != ColumnKind.Numeric)
        {
            var name = function.ToString().ToUpperInvariant();
            throw new RequestException(DiagnosticCode.InvalidValue,
                $"{name} hanya untuk kolom angka, sedangkan {column.Column} bertipe {info.BaseType}.",
                $"{name} needs a numeric column, but {column.Column} is of type {info.BaseType}.");
        }
        return Filtered(new(function, column, distinct), adjective);
    }

    /// <summary>The rows of this table point to the rows listed, so each of those has its own number of them.</summary>
    private bool Points(string table) => table != _draft.From && schema.Keys(table, _draft.From).Count == 1;

    /// <summary>The table that links the rows to another: order_items between products and orders.</summary>
    private string? Link(string table) =>
        schema.Tables.Select(t => t.Name).Where(t => schema.Keys(t, _draft.From).Count == 1 && schema.Keys(t, table).Count == 1).ToList() is [var link] ? link : null;

    /// <summary>"lebih dari 3 pesanan" for a customer counts the orders that point to it, for a product the different orders it is in.</summary>
    private AggregateExpression CountOf(string table)
    {
        if (table == _draft.From || schema.Keys(table, _draft.From).Count > 0 || Link(table) is not { } link)
            return new(AggregateFunction.Count, new Star(table));
        Notes.Add(LinkNote(table, link));
        return new(AggregateFunction.Count, new ColumnRef(link, schema.Keys(link, table)[0].Columns[0].Column), Distinct: true);
    }

    private Wording LinkNote(string table, string link) =>
        new($"Hubungan {_draft.From} dan {table} diperiksa lewat tabel {link}.", $"The link between {_draft.From} and {table} is checked in the table {link}.");

    /// <summary>"jumlah pesanan tahun ini", "pegawai terbanyak di kota 'Jakarta'": what describes the counted rows limits which of them count.</summary>
    /// <param name="compared">What the number is compared with was read before, so "di atas 100 ribu" is about the rows themselves.</param>
    private AggregateExpression Filtered(AggregateExpression aggregate, Condition? adjective = null, bool compared = false)
    {
        if (aggregate.Filter is not null || aggregate.Table() is not { } table || !Points(table))
            return aggregate;
        return aggregate with { Filter = ReadFilters(table, compared ? Reading.Compared : Reading.Counted, adjective) };
    }

    /// <summary>"active products", "paid orders": a word from the table definition before the table it describes.</summary>
    private bool AtAdjective() => IsTable(At(1)) && (Current.Values.Count > 0 || Current.Columns.Any(c => c.Column.IsBoolean));

    private AggregateExpression? TotalOf(TableInfo table, Lexeme word)
    {
        if (table.Columns.Where(c => c.Kind == ColumnKind.Numeric && entities.HasWord(c, "total", "amount")).ToList() is not [var total])
            return null;
        Notes.Add(new($"'{word.Text}' dibaca sebagai jumlah semua nilai {total.Name} (SUM).", $"'{word.Text}' is read as the sum of all {total.Name} values (SUM)."));
        return new(AggregateFunction.Sum, new ColumnRef(table.Name, total.Name));
    }

    // ---- rankings ----

    /// <summary>
    /// "pegawai dengan gaji tertinggi", "the 3 lowest paid employees", "produk termurah", "bagian dengan pegawai terbanyak":
    /// the rows at the top. "gaji tertinggi" on its own is the MAX value and is read by <see cref="ParseSelectedColumn"/>.
    /// </summary>
    private bool ParseRanking()
    {
        int start = _pos, notes = Notes.Count;
        var limit = _draft.Limit;
        Skip(Concept.Where, Concept.With, Concept.Has, Concept.Eq);
        var verb = Is(Concept.Happened) && RanksAt(1) ? _lexemes[_pos++].Text : null; // "hired last", "yang masuk paling awal"
        bool introduced = _pos > start && Enumerable.Range(start, _pos - start).Any(i => _lexemes[i].Concept is not Concept.Noise);
        bool attached = introduced || _draft.Items.Count > 0 && !_separated;

        // "employees with the 3 highest salaries", "pegawai dengan 3 gaji tertinggi"
        if (introduced && limit is null && Current is { Number: { } top, Multiplier: 1 } && (RanksAt(1) || At(1).Columns.Count > 0 && RanksAt(2)))
        {
            SetLimit(top, Current);
            _pos++;
        }
        Expression? by = null;
        bool descending;
        if (RanksAt(0))
        {
            var word = Current;
            bool many = OfQuantity(word);
            descending = Is(Concept.High, Concept.BoundMax);
            _pos++;
            Skip(Concept.All);
            if (Is(Concept.Top))
                return Restore(); // "highest first" is an order, not a limit
            // "latest 3 orders", and after a query just "the latest 3". "Paling mahal 500" is a bound.
            if (word.ImpliedColumn is not null && Current.Number is { } count && (IsTable(At(1))
                || _followUp && Current.Multiplier == 1 && !word.Text.StartsWith("paling", StringComparison.OrdinalIgnoreCase) && _lexemes.Skip(_pos + 1).All(l => l.Concept is Concept.Noise)))
            {
                SetLimit(count, Current);
                _pos++;
            }
            int noun = _pos;
            // "the most expensive active products": the adjective says which products, the price ranks them.
            by = !many && AtAdjective() ? null : ParseMeasure(many);
            // A bare "highest salary" is a value. It ranks rows when it describes them: "with the highest salary", "highest paid employees".
            bool describes = attached || IsTable(Current) || At(noun - _pos).Columns.Any(c => c is { WithTable: true, TableFirst: false })
                || _pos - noun >= 2 && IsTable(_lexemes[_pos - 1]) && _lexemes[_pos - 2].Concept is not (Concept.From or Concept.All);
            if (by is ColumnRef value && !describes)
            {
                if (_draft.Limit is null || _draft.Items.Count > 0 || _followUp)
                    return Restore();
                _draft.Items.Add(new(value)); // "3 highest salaries"
            }
            bool ranksRows = by is null && (IsTable(Current) || AtAdjective() || attached);
            if (by is null && word.ImpliedColumn is { } hint && (ranksRows || _followUp && Current.Number is null))
            {
                _pos = noun;
                var implied = (hint == "@date" ? DateColumn(verb) : ImpliedColumn(hint)) ?? throw new RequestException(DiagnosticCode.MissingValue,
                    $"Kolom untuk '{word.Text}' tidak jelas di tabel {_draft.From}. Sebutkan kolomnya.",
                    $"It is not clear which column of {_draft.From} '{word.Text}' refers to. Name the column.");
                by = implied;
                if (hint == "@date")
                    Notes.Add(new($"'{word.Text}' menurut {implied.Column}.", $"'{word.Text}' by {implied.Column}."));
            }
            // "the 5 largest orders", "pesanan terbesar": an order has only one amount
            else if (ranksRows && !many && word.ImpliedColumn is null && Amounts(_draft.From) is [var amount])
            {
                _pos = noun;
                by = new ColumnRef(_draft.From, amount);
                Notes.Add(new($"'{word.Text}' menurut {amount}.", $"'{word.Text}' by {amount}."));
            }
        }
        else
        {
            if (!attached)
                return Restore();
            Skip();
            if (Current.Columns.Count > 0 && Current.Columns.All(c => c.Column.IsBoolean))
                return Restore(); // "produk aktif termahal"
            bool rows = !AtAggregate() && Current.Columns.Count == 0;
            by = ParseMeasure(many: true);
            Skip(Concept.Where, Concept.Eq);
            if (by is null || !RanksAt(0))
                return Restore();
            // "yang namanya max" is somebody's name, or a mistake. No text is the highest.
            if (KindOf(by) == ColumnKind.Text)
            {
                var text = by.Column()!.Column;
                throw new RequestException(DiagnosticCode.InvalidValue, $"'{Current.Text}' tidak berlaku untuk kolom teks {text}. Jika itu nilainya, tulis di antara tanda kutip: '{Current.Text}'.",
                    $"'{Current.Text}' does not apply to the text column {text}. If it is the value, put it between quotes: '{Current.Text}'.");
            }
            if (rows && !OfQuantity(Current) && by.Table() is { } of && Points(of))
            {
                var amounts = string.Join(", ", Amounts(of).Select(a => $"{of}.{a}"));
                throw new RequestException(DiagnosticCode.Ambiguous, $"'{of} {Current.Text}' bisa berarti yang paling banyak atau yang angkanya paling besar. Tulis '{of} terbanyak', atau sebutkan kolomnya{(amounts == "" ? "" : ": " + amounts)}.",
                    $"'{Current.Text}' may mean how many {of} there are or how large they are. Write 'most {of}', or name the column{(amounts == "" ? "" : ": " + amounts)}.");
            }
            descending = Is(Concept.High, Concept.BoundMax);
            _pos++;
            if (Is(Concept.Top))
                return Restore();
            if (by is AggregateExpression counted)
                by = Filtered(counted);
        }
        if (by is null)
            return Restore();
        Rank(by, descending);
        return true;

        bool Restore()
        {
            _pos = start;
            _draft.Limit = limit;
            Notes.RemoveRange(notes, Notes.Count - notes);
            return false;
        }
    }

    /// <summary>"pesanan terbanyak" is about how many there are. "pesanan terbesar" is not, or not surely.</summary>
    private static bool OfQuantity(Lexeme word) =>
        word.Concept is Concept.BoundMax or Concept.BoundMin || word.Text.ToLowerInvariant() is "terbanyak" or "tersedikit" or "most" or "fewest" or "least";

    /// <summary>"tertinggi", "most", and "paling banyak" unless a number follows, which makes it a bound.</summary>
    private bool RanksAt(int offset) => At(offset) is { ImpliedColumn: not null, Concept: Concept.High or Concept.Low } && !BoundsAt(offset)
        || At(offset).Concept is Concept.High or Concept.Low or Concept.BoundMax or Concept.BoundMin && At(offset + 1).Number is null;

    /// <summary>"paling mahal 3 juta" costs no more than that; "paling mahal 3" may well be a number of rows.</summary>
    private bool BoundsAt(int offset) => At(offset) is { ImpliedColumn: { } hint, Concept: Concept.High or Concept.Low } word && hint[0] != '@' && word.Text.StartsWith("paling", StringComparison.OrdinalIgnoreCase)
        && At(offset + 1).Number >= 1000 && !IsTable(At(offset + 2)) && At(offset + 2).Concept is not Concept.Data;

    /// <summary>What rows can be ranked or ordered by: a column, an aggregate, or the number of rows of a table.</summary>
    /// <param name="many">The word in question is about quantity, so a table name stands for its number of rows.</param>
    private Expression? ParseMeasure(bool many)
    {
        Skip();
        if (AtAggregate())
            return ParseAggregate();
        if (Current.Columns.Count > 0)
        {
            var lexeme = Current;
            var column = ParseColumn()!;
            if (!Is(Concept.Avg) || Info(column).Kind != ColumnKind.Numeric)
                return Totalled(lexeme, column);
            _pos++; // "gaji rata-rata"
            return new AggregateExpression(AggregateFunction.Avg, column);
        }
        if (!many)
            return null;
        Condition? adjective = null;
        if (AtAdjective() && Points(OneTable(At(1)).Name))
        {
            adjective = Described(OneTable(At(1)), Current); // "the most paid orders"
            _pos++;
        }
        return IsTable(Current) && Countable(OneTable(Current).Name) ? Filtered(CountOf(TakeTable().Name), adjective) : null;
    }

    /// <summary>Rows of another table can be counted per row listed; rows of the queried table only per column shown.</summary>
    private bool Countable(string table) => table != _draft.From
        ? schema.Keys(table, _draft.From).Count > 0 || Link(table) is not null
        : _draft.GroupBy.Count > 0 || _draft.Items.Count > 0 && _draft.Items.All(i => i.Expression is ColumnRef);

    /// <summary>"5 customers with the highest order total": a join would list a customer once per order, so the best of them counts.</summary>
    private Expression OncePerRow(Expression by, bool descending) =>
        by is ColumnRef column && Points(column.Table) && _draft.GroupBy.Count == 0 && !_draft.Joins.ContainsKey(column.Table) && !_draft.Items.Any(i => i.Expression.Table() == column.Table)
            ? Filtered(new AggregateExpression(descending ? AggregateFunction.Max : AggregateFunction.Min, column)) : by;

    private void Rank(Expression by, bool descending)
    {
        by = OncePerRow(by, descending);
        _draft.OrderBy.RemoveAll(_oldOrder.Contains);
        _draft.OrderBy.Add(new(by, descending));
        // MySQL sorts NULL before every value, so the "lowest" would be a row that has none.
        if (!descending && by is ColumnRef column && Info(column).Nullable)
            _draft.Add(new NullCheckExpression(column, Negated: true));
        else if (!descending && by is AggregateExpression { Function: not AggregateFunction.Count } a && a.Table() is { } child && Points(child))
            _draft.Add(new ExistsExpression(schema.Keys(child, _draft.From)[0], Negated: false, a.Filter));
        if (_draft.Limit is not null)
            return;
        _draft.Limit = 1;
        Notes.Add(new($"Hanya satu baris ditampilkan, walaupun nilai teratas bisa dimiliki beberapa baris. Tulis jumlahnya untuk melihat lebih banyak, misalnya '5 {_draft.From} ...'.",
            $"Only one row is shown, although several rows can share the top value. Give a number to see more, for example '5 {_draft.From} ...'."));
    }

    private void SetLimit(decimal number, Lexeme from)
    {
        if (number < 1 || number != decimal.Truncate(number) || number > long.MaxValue)
        {
            throw new RequestException(DiagnosticCode.InvalidValue, $"Batas jumlah baris harus bilangan bulat positif, bukan {from.Text}.",
                $"The number of rows must be a positive whole number, not {from.Text}.");
        }
        _draft.Limit = (long)number;
    }
}
