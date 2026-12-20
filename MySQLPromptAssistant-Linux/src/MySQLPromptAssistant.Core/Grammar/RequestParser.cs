using System.Globalization;
using MySQLPromptAssistant.Core.EntityRecognition;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.Grammar;

/// <summary>
/// Recursive-descent parser from lexemes to a query. Every lexeme must be used or be a known filler word;
/// anything else is an error, so a request is never half understood.
/// </summary>
internal sealed class RequestParser(DatabaseSchema schema, EntityMatcher entities, List<Lexeme> lexemes)
{
    private enum Op { Equal, NotEqual, Greater, GreaterOrEqual, Less, LessOrEqual, Between, Range, In, Contains, StartsWith, EndsWith, Null }

    private readonly List<Lexeme> _lexemes = lexemes;
    private Draft _draft = null!;
    private int _pos;
    private Expression? _lastOperand;
    private bool _unbracketedAnd;
    private bool _countRows;

    public List<string> Notes { get; } = [];

    // ---- cursor ----

    private static readonly Lexeme EndOfInput = new("akhir kalimat") { Symbol = "" };
    private Lexeme At(int offset) => _pos + offset < _lexemes.Count ? _lexemes[_pos + offset] : EndOfInput;
    private Lexeme Current => At(0);
    private bool End => _pos >= _lexemes.Count;
    private bool Is(params ReadOnlySpan<Concept> concepts) => Current.Concept is { } c && concepts.Contains(c);
    private bool IsSymbol(string symbol) => Current.Symbol == symbol;
    private bool Accept(params ReadOnlySpan<Concept> concepts)
    {
        if (!Is(concepts))
            return false;
        _pos++;
        return true;
    }
    private void Skip(params ReadOnlySpan<Concept> concepts)
    {
        while (Is(Concept.Noise) || Is(concepts))
            _pos++;
    }
    private static bool IsTable(Lexeme l) => l.Tables.Count > 0 && l.Columns.Count == 0;

    private T? Try<T>(Func<T?> parse) where T : class
    {
        int start = _pos;
        var result = parse();
        if (result is null)
            _pos = start;
        return result;
    }

    // ---- entry points ----

    public SelectQuery ParseNew()
    {
        // "urutkan pegawai berdasarkan gaji" reads as "pegawai, urutkan berdasarkan gaji".
        if (Is(Concept.OrderBy, Concept.GroupBy, Concept.Limit, Concept.JoinInner))
        {
            int table = _lexemes.FindIndex(l => l.Tables.Count > 0);
            (_lexemes[0], _lexemes[table]) = (_lexemes[table] with { Columns = [] }, _lexemes[0]);
            if (_lexemes[table].Concept == Concept.JoinInner && _lexemes.ElementAtOrDefault(table + 1)?.Concept is Concept.With or Concept.And)
                _lexemes.RemoveAt(table + 1);
        }
        _draft = new Draft(schema, FindFromTable());
        ParseSelectList();
        ParseClauses();
        if (_draft.Items.Count == 0)
            _draft.Items.Add(new(_countRows ? new AggregateExpression(AggregateFunction.Count, new Star(_draft.From)) : new Star(_draft.From)));
        AddStarsForExplicitJoins();
        return _draft.ToQuery();
    }

    public SelectQuery ParseFollowUp(SelectQuery previous)
    {
        _draft = Draft.FromQuery(schema, previous);
        if (Accept(Concept.Or))
        {
            var or = ParseOr() ?? throw Unexpected();
            if (_draft.Where is null || or.HasAggregate())
                throw new RequestException(DiagnosticCode.Ambiguous, "Belum ada kondisi yang bisa digabung dengan ATAU.");
            _draft.Where = LogicalExpression.Combine(LogicalOperator.Or, _draft.Where, or);
        }
        ParseClauses();
        AddStarsForExplicitJoins();
        return _draft.ToQuery();
    }

    /// <summary>"tampilkan pegawai left join bagian" asks for the columns of both tables.</summary>
    private void AddStarsForExplicitJoins()
    {
        if (_draft.Items.All(i => i.Expression is Star))
        {
            foreach (var table in _explicitJoins.Where(t => !_draft.Items.Any(i => i.Expression.Table() == t)))
                _draft.Items.Add(new(new Star(table)));
        }
    }
    private readonly List<string> _explicitJoins = [];

    // ---- tables and columns ----

    private string FindFromTable()
    {
        bool Grouping(int i) => i > 0 && _lexemes[i - 1].Concept is Concept.GroupBy or Concept.By or Concept.HasNo or Concept.Including;

        for (int i = 0; i + 1 < _lexemes.Count; i++)
        {
            if (_lexemes[i].Concept == Concept.From && _lexemes[i + 1].Tables.Count > 0)
                return OneTable(_lexemes[i + 1]).Name;
        }
        for (int i = 0; i < _lexemes.Count; i++)
        {
            if (IsTable(_lexemes[i]) && !Grouping(i))
                return OneTable(_lexemes[i]).Name;
        }

        // No table named: take the one that has every mentioned column, if there is exactly one.
        var mentions = _lexemes.Where(l => l.Columns.Count > 0).Select(l => l with { Columns = PreferBaseTables(l.Columns) }).ToList();
        if (mentions.Count == 0)
        {
            if (_lexemes.FirstOrDefault(l => l.IsUnknown) is { } unknown)
                throw UnknownWord(unknown);
            throw new RequestException(DiagnosticCode.MissingTable,
                $"Tabel belum disebut. Tabel yang ada: {string.Join(", ", schema.Tables.Select(t => t.Name))}.");
        }
        var common = schema.Tables.Where(t => mentions.All(m => m.Columns.Any(c => c.Table == t))).ToList();
        if (common.Count == 1)
            return common[0].Name;
        if (common.Count == 0 && mentions.FirstOrDefault(m => m.Columns.DistinctBy(c => c.Table).Count() == 1) is { } unique)
            return unique.Columns[0].Table.Name;
        var first = common.Count > 1 ? mentions[0] : mentions.First(m => m.Columns.Count > 1);
        throw AmbiguousColumn(first, common.Count > 1 ? first.Columns.Where(c => common.Contains(c.Table)) : first.Columns);
    }

    /// <summary>A view repeats the columns of its tables, so it is used only when it is named or has no alternative.</summary>
    private static IReadOnlyList<ColumnMatch> PreferBaseTables(IReadOnlyList<ColumnMatch> columns) =>
        columns.Any(c => !c.Table.IsView) ? [.. columns.Where(c => !c.Table.IsView)] : columns;

    private static TableInfo OneTable(Lexeme l) => l.Tables.Count == 1 ? l.Tables[0]
        : throw new RequestException(DiagnosticCode.AmbiguousTable, $"'{l.Text}' bisa berarti tabel {string.Join(" atau ", l.Tables.Select(t => t.Name))}. Tulis nama tabelnya dengan lengkap.");

    private static RequestException AmbiguousColumn(Lexeme l, IEnumerable<ColumnMatch> options)
    {
        var names = options.Select(c => $"{c.Table.Name}.{c.Column.Name}").ToList();
        return new(DiagnosticCode.AmbiguousColumn, $"'{l.Text}' bisa berarti {string.Join(" atau ", names)}. Tulis lengkap, misalnya {names[0]}.");
    }

    private RequestException UnknownWord(Lexeme l)
    {
        var hint = entities.Suggest(l.Text) is { } name ? $" Apakah maksudnya '{name}'?" : " Nilai teks harus di antara tanda kutip, misalnya 'Budi'.";
        return new(DiagnosticCode.UnknownWord, $"Kata '{l.Text}' tidak dikenal.{hint}");
    }

    private RequestException Unexpected()
    {
        if (Current.IsUnknown)
            return UnknownWord(Current);
        return End
            ? new(DiagnosticCode.Grammar, "Permintaan belum lengkap.")
            : new(DiagnosticCode.Grammar, $"Maksud '{Current.Text}' di bagian ini tidak jelas. Coba tulis ulang dengan kalimat yang lebih sederhana.");
    }

    /// <summary>
    /// Reads a column. A column of the FROM table wins, then one of a table already in use, then the only
    /// candidate left. Anything else is ambiguous and reported.
    /// </summary>
    private ColumnRef? ParseColumn()
    {
        if (Current.Columns.Count == 0)
            return null;
        var lexeme = Current;
        _pos++;
        var options = lexeme.Columns;

        // "gaji pegawai", "nama dari tabel pegawai": the table name only says whose column it is.
        int start = _pos;
        Skip(Concept.From);
        if (IsTable(Current) && options.Where(c => Current.Tables.Contains(c.Table)).ToList() is { Count: > 0 } owned)
        {
            options = owned;
            _pos++;
        }
        else
        {
            _pos = start;
        }

        var used = _draft.Expressions().Select(e => e.Table()).Concat(_draft.Joins.Keys).ToHashSet();
        foreach (var group in new[]
        {
            options.Where(c => c.Table.Name == _draft.From),
            options.Where(c => used.Contains(c.Table.Name)),
            options.Where(c => _lexemes.Any(l => IsTable(l) && l.Tables.Contains(c.Table))),
            PreferBaseTables(options),
        })
        {
            var ranked = group.OrderBy(c => c.Rank).ToList();
            if (ranked.Count == 0)
                continue;
            // A worse-ranked match in the same table loses; matches in different tables are a real ambiguity.
            var best = ranked.Where(c => c.Rank == ranked[0].Rank || c.Table != ranked[0].Table).ToList();
            return best.Count == 1 ? new(best[0].Table.Name, best[0].Column.Name) : throw AmbiguousColumn(lexeme, best);
        }
        throw new InvalidOperationException();
    }

    private ColumnInfo Info(ColumnRef c) => schema.Find(c.Table)!.Find(c.Column)!;

    // ---- SELECT list ----

    private void ParseSelectList()
    {
        while (!End)
        {
            Skip(Concept.Show, Concept.ColumnNoun);
            if (Is(Concept.Calculate))
            {
                // "hitung pegawai", "berapa pegawai" count rows; "hitung rata-rata gaji" names its own function.
                bool question = Current.Text.StartsWith("berapa", StringComparison.OrdinalIgnoreCase);
                _countRows = true;
                _pos++;
                Skip(Concept.All, Concept.Data);
                if (Current.Tables.Count > 0)
                    _draft.Items.Add(new(new AggregateExpression(AggregateFunction.Count, new Star(TakeTable().Name)), ParseAlias()));
                else if (Current.Columns.Count > 0 && !question && !StartsCondition())
                    throw new RequestException(DiagnosticCode.Ambiguous, $"Apa yang dihitung dari {Current.Text}? Tulis 'total', 'rata-rata' atau 'banyaknya' {Current.Text}.");
                continue;
            }
            if (Accept(Concept.Distinct))
            {
                _draft.Distinct = true;
                continue;
            }
            if (Accept(Concept.All, Concept.Data))
                continue;
            if (Is(Concept.Limit) && At(1).Number is null)
            {
                _pos++; // "tampilkan hanya nama"
                continue;
            }
            if (ParseLimit())
                continue;
            if (StartsCondition())
            {
                ShowConditionOperand();
                return;
            }

            if (ParseAggregate() is { } aggregate)
                _draft.Items.Add(new(aggregate, ParseAlias()));
            else if (Current.Columns.Count > 0)
                ParseSelectedColumn();
            else if (Current.Tables.Count > 0)
                _draft.Items.Add(new(new Star(TakeTable().Name)));
            else
                return;

            if (!AcceptListSeparator())
                return;
        }
    }

    /// <summary>"tampilkan gaji di atas 5 juta", without "yang", asks to see gaji as well as to filter on it.</summary>
    private void ShowConditionOperand()
    {
        int start = _pos;
        if ((Current.Columns.Count > 0 || AtAggregate()) && (ParseAggregate() ?? (Expression?)ParseColumn()) is { } shown
            && !_draft.Items.Any(i => i.Expression == shown || i.Expression is Star s && s.Table == shown.Table()))
        {
            _draft.Items.Add(new(shown));
            Notes.Add($"'{_lexemes[start].Text}' ditampilkan dan juga dipakai sebagai syarat.");
        }
        _pos = start;
    }

    private void ParseSelectedColumn()
    {
        var column = ParseColumn()!;
        if (Is(Concept.High, Concept.Low) && At(1).Number is null)
        {
            bool high = Is(Concept.High);
            _pos++;
            if (_draft.Limit is not null)
                _draft.OrderBy.Add(new(column, high)); // "5 gaji tertinggi"
            else
            {
                _draft.Items.Add(new(new AggregateExpression(high ? AggregateFunction.Max : AggregateFunction.Min, column), ParseAlias()));
                return;
            }
        }
        if (Accept(Concept.Distinct))
            _draft.Distinct = true;
        if (_draft.Items.Any(i => i.Expression == column || i.Expression is Star s && s.Table == column.Table))
            throw new RequestException(DiagnosticCode.Ambiguous, $"Kolom {column.Column} sudah ada di query.");
        _draft.Items.Add(new(column, ParseAlias()));
    }

    private TableInfo TakeTable()
    {
        var table = OneTable(Current);
        _pos++;
        return table;
    }

    private string? ParseAlias()
    {
        if (!Accept(Concept.As))
            return null;
        var alias = Current is { IsUnknown: true } or { Quoted: not null } or { IsEntity: true } ? Current.Text
            : throw new RequestException(DiagnosticCode.MissingValue, "Nama alias setelah 'sebagai' belum ditulis.");
        _pos++;
        return alias;
    }

    /// <summary>Consumes "dan", "," or "beserta" only when another item to show follows.</summary>
    private bool AcceptListSeparator()
    {
        int start = _pos;
        bool with = Is(Concept.With);
        bool separator = Accept(Concept.And, Concept.Beserta, Concept.With);
        if (!separator && IsSymbol(","))
        {
            _pos++;
            separator = true;
            Accept(Concept.And);
        }
        int item = _pos;
        Skip(Concept.ColumnNoun, Concept.All, Concept.Data, Concept.Distinct);
        if (separator && (Current.IsEntity || AtAggregate()) && !(with && (StartsCondition() || AtSuperlative())))
        {
            _pos = item;
            return true;
        }
        _pos = start;
        return false;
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
            Skip(Concept.All, Concept.From);
            more = Accept(Concept.Distinct);
            distinct |= more;
        }
        bool counts = concept is Concept.Count or Concept.Jumlah or Concept.Sum;
        if (counts && Accept(Concept.Data))
            Skip(Concept.From);
        // "jumlah pegawai": a table name means its rows, even when a column has the same name.
        if (counts && (IsTable(Current) || Current.Tables.Count > 0 && concept == Concept.Count))
        {
            var table = OneTable(Current).Name;
            _pos++;
            return new(AggregateFunction.Count, new Star(table));
        }
        if (Current.Columns.Count == 0)
        {
            return concept is Concept.Count or Concept.Jumlah ? new(AggregateFunction.Count, new Star(_draft.From))
                : throw new RequestException(DiagnosticCode.MissingValue, $"Kolom untuk '{start.Text}' belum disebut.");
        }

        var column = ParseColumn()!;
        var info = Info(column);
        distinct |= Accept(Concept.Distinct);
        var function = concept switch
        {
            Concept.Avg => AggregateFunction.Avg,
            Concept.High or Concept.BoundMax => AggregateFunction.Max,
            Concept.Low or Concept.BoundMin => AggregateFunction.Min,
            Concept.Sum => AggregateFunction.Sum,
            Concept.Jumlah when info.Kind == ColumnKind.Numeric && !schema.IsKey(column.Table, info) && !distinct => AggregateFunction.Sum,
            _ => AggregateFunction.Count,
        };
        if (concept == Concept.Jumlah)
        {
            Notes.Add(function == AggregateFunction.Sum
                ? $"'jumlah' dibaca sebagai total nilai {column.Column} (SUM). Untuk banyaknya baris, tulis 'banyaknya data'."
                : $"'jumlah' dibaca sebagai banyaknya {column.Column} yang terisi (COUNT).");
        }
        else if (function == AggregateFunction.Count && !distinct && !info.PrimaryKey && !info.Unique)
            Notes.Add($"Semua baris yang {column.Column}-nya terisi dihitung, termasuk nilai yang sama. Untuk nilai yang berbeda saja, tambahkan 'unik'.");
        if (function is AggregateFunction.Sum or AggregateFunction.Avg && info.Kind != ColumnKind.Numeric)
        {
            throw new RequestException(DiagnosticCode.InvalidValue,
                $"{function.ToString().ToUpperInvariant()} hanya untuk kolom angka, sedangkan {column.Column} bertipe {info.DataType}.");
        }
        return new(function, column, distinct);
    }

    // ---- clauses ----

    private void ParseClauses()
    {
        while (!End)
        {
            Skip(Concept.And, Concept.Then, Concept.Show);
            if (End)
                return;
            if (IsSymbol(",") || IsSymbol(".") || IsSymbol(";"))
            {
                _pos++;
                continue;
            }
            if (!ParseClause())
                throw Unexpected();
        }
    }

    private bool ParseClause()
    {
        if (StartsCondition())
            return ParseWhere();
        if (ParseLimit())
            return true;
        switch (Current.Concept)
        {
            case Concept.Where or Concept.With or Concept.ConditionNoun:
                return ParseIntroduced();
            case Concept.From or Concept.In:
                return ParseFrom();
            case Concept.GroupBy or Concept.By:
                return ParseGroupBy();
            case Concept.OrderBy:
                _pos++;
                _draft.OrderBy = ParseOrder();
                return true;
            case Concept.JoinInner or Concept.JoinLeft or Concept.JoinRight:
                return ParseJoin();
            case Concept.Including:
                return ParseIncluding();
            case Concept.Top when _draft.Limit is not null:
                _pos++; // "10 pegawai pertama"
                return true;
            case Concept.Distinct:
                _pos++;
                return _draft.Distinct = true;
            case Concept.Add:
                return ParseAdd();
            case Concept.Remove:
                return ParseRemove();
            case Concept.Replace:
                return ParseReplace();
            default:
                return false;
        }
    }

    private bool ParseWhere()
    {
        var condition = ParseOr();
        if (condition is null)
            return false;
        _draft.AddCondition(condition);
        return true;
    }

    /// <summary>"yang ...", "dengan ...": a condition, "gaji tertinggi", a join type or one more column.</summary>
    private bool ParseIntroduced()
    {
        bool with = Is(Concept.With);
        _pos++;
        Skip(Concept.Where, Concept.With, Concept.ConditionNoun);
        if (Is(Concept.JoinInner, Concept.JoinLeft, Concept.JoinRight, Concept.Distinct, Concept.OrderBy, Concept.Limit))
            return true;
        if (AtSuperlative())
        {
            ParseSuperlative();
            return true;
        }
        if (StartsCondition())
            return ParseWhere();
        if (with && (Current.Columns.Count > 0 || AtAggregate()))
        {
            ParseSelectList();
            return true;
        }
        return false;
    }

    private bool ParseFrom()
    {
        _pos++;
        Skip();
        if (Current.Tables.Count == 0)
            return false;
        do
        {
            Skip();
            var table = TakeTable().Name;
            if (table != _draft.From)
                AddJoin(table, _draft.JoinType);
        }
        while (Try(() => (Accept(Concept.And) || IsSymbol(",") && ++_pos > 0) && IsTable(Current) ? Current : null) is not null);
        return true;
    }

    private bool ParseGroupBy()
    {
        bool by = Is(Concept.By);
        _pos++;
        Skip(Concept.By, Concept.GroupBy, Concept.ColumnNoun);
        if (by && !_draft.Items.Any(i => i.Expression is AggregateExpression))
        {
            throw new RequestException(DiagnosticCode.Ambiguous,
                "'berdasarkan' di sini tidak jelas. Tulis 'urutkan berdasarkan ...' atau 'kelompokkan berdasarkan ...'.");
        }
        var columns = new List<ColumnRef>();
        do
        {
            Skip(Concept.ColumnNoun);
            columns.Add(ParseColumn() ?? ParseGroupTable() ?? throw Unexpected());
        }
        while (Try(() => (Accept(Concept.And) || IsSymbol(",") && ++_pos > 0) && Current.IsEntity && !StartsCondition() ? Current : null) is not null);
        _draft.GroupBy.AddRange(columns.Except(_draft.GroupBy));
        return true;
    }

    /// <summary>"per bagian" where bagian is a table: groups by the foreign key that points to it.</summary>
    private ColumnRef? ParseGroupTable()
    {
        if (Current.Tables.Count == 0)
            return null;
        var table = TakeTable().Name;
        var keys = schema.ForeignKeys.Where(k => k.Table == _draft.From && k.ReferencedTable == table && k.Columns.Count == 1).ToList();
        if (keys.Count != 1)
        {
            throw new RequestException(DiagnosticCode.Ambiguous,
                $"Kolom pengelompokan untuk tabel {table} tidak jelas. Sebutkan kolomnya, misalnya 'per {table}.{schema.Find(table)!.Columns[0].Name}'.");
        }
        var column = keys[0].Columns[0].Column;
        Notes.Add($"'per {table}' dikelompokkan dengan kolom {_draft.From}.{column}.");
        return new(_draft.From, column);
    }

    private List<OrderByItem> ParseOrder()
    {
        var items = new List<OrderByItem>();
        bool? leading = null;
        while (true)
        {
            Skip(Concept.By, Concept.From, Concept.Where, Concept.ColumnNoun, Concept.Data);
            if (leading is null && ParseDirection() is { } first)
            {
                leading = first;
                continue;
            }
            var expression = ParseAggregate() ?? (Expression?)ParseColumn();
            if (expression is null)
            {
                if (items.Count == 0)
                    throw new RequestException(DiagnosticCode.MissingValue, "Kolom untuk pengurutan belum disebut. Contoh: urutkan berdasarkan gaji tertinggi");
                return items;
            }
            Skip(Concept.Where, Concept.From);
            items.Add(new(expression, ParseDirection() ?? leading ?? false));
            leading = null;

            if (Try(() => (Accept(Concept.And) || IsSymbol(",") && ++_pos > 0) && (Current.Columns.Count > 0 || AtAggregate()) && !StartsCondition() ? Current : null) is null)
                return items;
        }
    }

    /// <summary>True for descending.</summary>
    private bool? ParseDirection()
    {
        if (Is(Concept.High, Concept.Low) && AtAggregate() is false || Is(Concept.Desc, Concept.Asc))
        {
            bool descending = Is(Concept.Desc, Concept.High);
            _pos++;
            return descending;
        }
        if (Is(Concept.High, Concept.Low))
        {
            bool descending = Is(Concept.High); // "urutkan tertinggi gaji"
            _pos++;
            return descending;
        }
        return null;
    }

    /// <summary>"batasi 10 data", "maksimal 10 baris", "5 teratas", "top 5" and, before a table name, "5 pegawai".</summary>
    private bool ParseLimit()
    {
        int start = _pos;
        bool explicitLimit = Accept(Concept.Limit, Concept.Top);
        bool bound = !explicitLimit && Accept(Concept.BoundMax);
        if (explicitLimit)
            Skip(Concept.Into, Concept.Until, Concept.Limit, Concept.BoundMax, Concept.Top);
        if (Current.Number is not { } number)
        {
            if (explicitLimit && _lexemes[start].Concept == Concept.Limit)
                throw new RequestException(DiagnosticCode.MissingValue, "Jumlah baris untuk batasan belum disebut. Contoh: batasi 10 data");
            _pos = start;
            return false;
        }
        bool counted = At(1).Concept is Concept.Data or Concept.Top || At(1).Tables.Count > 0;
        bool ranked = At(1).Columns.Count > 0 && At(2).Concept is Concept.High or Concept.Low;
        if (!explicitLimit && !counted && !ranked && !(bound && _pos + 1 == _lexemes.Count))
        {
            _pos = start;
            return false;
        }
        if (number < 1 || number != decimal.Truncate(number) || number > long.MaxValue)
            throw new RequestException(DiagnosticCode.InvalidValue, $"Batas jumlah baris harus bilangan bulat positif, bukan {Current.Text}.");
        _draft.Limit = (long)number;
        _pos++;
        while (Accept(Concept.Data, Concept.Top, Concept.Noise))
        {
        }
        if (_draft.Items.Count > 0 && IsTable(Current) && OneTable(Current).Name == _draft.From)
            _pos++;
        return true;
    }

    private bool ParseJoin()
    {
        var type = Current.Concept switch { Concept.JoinLeft => JoinType.Left, Concept.JoinRight => JoinType.Right, _ => JoinType.Inner };
        _pos++;
        Skip(Concept.With, Concept.From);
        if (Current.Tables.Count == 0)
        {
            // "... dengan left join": applies to the joins the columns need.
            _draft.JoinType = type;
            return type != JoinType.Inner || End;
        }
        AddJoin(TakeTable().Name, type);
        return true;
    }

    private void AddJoin(string table, JoinType type)
    {
        _draft.Joins[table] = type;
        _explicitJoins.Add(table);
    }

    /// <summary>"termasuk pegawai yang tidak punya bagian" keeps all pegawai; "termasuk bagian yang tidak punya pegawai" keeps all bagian.</summary>
    private bool ParseIncluding()
    {
        _pos++;
        Skip(Concept.Where, Concept.All, Concept.Data);
        var keep = Current.Tables.Count > 0 ? TakeTable().Name : _draft.From;
        Skip(Concept.Where);
        if (!Accept(Concept.HasNo))
            return false;
        Skip(Concept.Data);
        if (Current.Tables.Count == 0)
            return false;
        var other = TakeTable().Name;
        if (keep != _draft.From && other != _draft.From || keep == other)
            return false;
        _draft.Joins[keep == _draft.From ? other : keep] = keep == _draft.From ? JoinType.Left : JoinType.Right;
        return true;
    }

    private bool AtSuperlative()
    {
        if (Is(Concept.High, Concept.Low))
            return AtAggregate();
        int next = IsTable(At(1)) ? 2 : 1;
        return Current.Columns.Count > 0 && At(next).Concept is Concept.High or Concept.Low && At(next + 1).Number is null;
    }

    /// <summary>"pegawai dengan gaji tertinggi": the rows at the top, not the MAX value.</summary>
    private void ParseSuperlative()
    {
        bool? high = Is(Concept.High, Concept.Low) ? Is(Concept.High) : null;
        if (high is not null)
            _pos++;
        Skip();
        var column = ParseColumn()!;
        if (high is null)
        {
            high = Is(Concept.High);
            _pos++;
        }
        _draft.OrderBy.Add(new(column, high.Value));
        if (_draft.Limit is null)
        {
            _draft.Limit = 1;
            Notes.Add($"Hanya satu baris ditampilkan. Jika beberapa baris punya {column.Column} yang sama, tulis jumlahnya, misalnya '5 data dengan {column.Column} tertinggi'.");
        }
    }

    // ---- follow-up edits ----

    private bool ParseAdd()
    {
        _pos++;
        Skip(Concept.ColumnNoun);
        if (Is(Concept.OrderNoun))
        {
            _pos++;
            _draft.OrderBy.AddRange(ParseOrder());
            return true;
        }
        if (Accept(Concept.LimitNoun))
            return ParseLimitValue();
        if (Accept(Concept.GroupNoun))
        {
            _pos--;
            return ParseGroupBy();
        }
        if (!StartsCondition() && (Current.Columns.Count > 0 || AtAggregate()))
            ParseSelectList();
        return true;
    }

    private bool ParseLimitValue()
    {
        Skip(Concept.Into);
        if (Current.Number is null)
            throw new RequestException(DiagnosticCode.MissingValue, "Jumlah baris untuk batasan belum disebut. Contoh: batasi 10 data");
        _lexemes.Insert(_pos, new("batasi") { Concept = Concept.Limit });
        return ParseLimit();
    }

    private bool ParseRemove()
    {
        _pos++;
        bool all = Accept(Concept.All);
        Skip();
        switch (Current.Concept)
        {
            case Concept.OrderNoun or Concept.OrderBy:
                _pos++;
                _draft.OrderBy = _draft.OrderBy.Count > 0 ? [] : throw Nothing("pengurutan");
                return true;
            case Concept.LimitNoun or Concept.Limit:
                _pos++;
                _draft.Limit = _draft.Limit is not null ? null : throw Nothing("batasan");
                return true;
            case Concept.GroupNoun:
                _pos++;
                if (_draft.GroupBy.Count == 0)
                    throw Nothing("pengelompokan");
                _draft.Items.RemoveAll(i => _draft.GroupBy.Contains(i.Expression));
                _draft.GroupBy = [];
                return true;
            case Concept.ConditionNoun:
                _pos++;
                RemoveConditions(all);
                return true;
        }
        Skip(Concept.ColumnNoun);
        if (Current.Columns.Count == 0)
            return false;
        do
        {
            var column = ParseColumn()!;
            if (_draft.Items.RemoveAll(i => i.Expression.Column() == column) == 0)
                throw new RequestException(DiagnosticCode.UnknownColumn, $"Kolom {column.Column} tidak ada di daftar kolom yang ditampilkan.");
            if (!_draft.Expressions().Any(e => e.Table() == column.Table))
                _draft.Joins.Remove(column.Table);
        }
        while (Try(() => (Accept(Concept.And) || IsSymbol(",") && ++_pos > 0) && Current.Columns.Count > 0 ? Current : null) is not null);
        if (_draft.Items.Count == 0)
            throw new RequestException(DiagnosticCode.Grammar, "Query harus menampilkan paling sedikit satu kolom.");
        return true;
    }

    private static RequestException Nothing(string what) => new(DiagnosticCode.NoContext, $"Query terakhir tidak punya {what}.");

    /// <summary>Removes one condition. With several present, the request must say which one, or "semua".</summary>
    private void RemoveConditions(bool all)
    {
        var column = ParseColumn();
        var terms = new[] { _draft.Where, _draft.Having }.OfType<Condition>()
            .SelectMany(c => c is LogicalExpression { Operator: LogicalOperator.And } and ? and.Terms : [c]).ToList();
        if (terms.Count == 0)
            throw Nothing("kondisi");
        var removed = column is null ? terms : terms.Where(t => t.Expressions().All(e => e.Column() == column)).ToList();
        if (removed.Count == 0)
            throw new RequestException(DiagnosticCode.UnknownColumn, $"Tidak ada kondisi tersendiri untuk kolom {column!.Column}.");
        if (column is null && !all && terms.Count > 1)
        {
            throw new RequestException(DiagnosticCode.Ambiguous,
                $"Ada {terms.Count} kondisi. Tulis 'semua kondisi' atau sebutkan kolomnya, misalnya 'kondisi {terms[0].Expressions().First().Column()?.Column}'.");
        }
        _draft.Where = _draft.Having = null;
        foreach (var term in terms.Except(removed))
            _draft.AddCondition(term);
    }

    private bool ParseReplace()
    {
        _pos++;
        bool all = Accept(Concept.All);
        Skip();
        switch (Current.Concept)
        {
            case Concept.ConditionNoun:
                _pos++;
                RemoveConditions(all);
                Skip(Concept.Into, Concept.Where);
                return StartsCondition() ? ParseWhere() : throw new RequestException(DiagnosticCode.MissingValue, "Kondisi pengganti belum ditulis.");
            case Concept.OrderNoun:
                _pos++;
                Skip(Concept.Into);
                _draft.OrderBy = ParseOrder();
                return true;
            case Concept.LimitNoun or Concept.Limit:
                _pos++;
                return ParseLimitValue();
            case Concept.GroupNoun:
                _draft.Items.RemoveAll(i => _draft.GroupBy.Contains(i.Expression));
                _draft.GroupBy = [];
                _pos++;
                Skip(Concept.Into);
                _pos--;
                return ParseGroupBy();
            default:
                return false;
        }
    }

    // ---- conditions ----

    /// <summary>Looks ahead without consuming: is there a condition here?</summary>
    private bool StartsCondition()
    {
        int start = _pos, notes = Notes.Count;
        var operand = _lastOperand;
        try
        {
            Skip(Concept.Where, Concept.With, Concept.ConditionNoun);
            while (IsSymbol("("))
                _pos++;
            return ParseOperandAndOperator() is not null;
        }
        finally
        {
            _pos = start;
            Notes.RemoveRange(notes, Notes.Count - notes);
            _lastOperand = operand;
        }
    }

    private Condition? ParseOr()
    {
        bool outer = _unbracketedAnd;
        _unbracketedAnd = false;
        var first = ParseAnd();
        if (first is null)
            return null;
        var terms = new List<Condition> { first };
        while (Try(() => Accept(Concept.Or) ? ParseAnd() : null) is { } next)
            terms.Add(next);
        if (terms.Count > 1 && _unbracketedAnd)
            Notes.Add("'dan' dikerjakan lebih dulu daripada 'atau'. Pakai tanda kurung jika maksudnya lain.");
        _unbracketedAnd = outer;
        return LogicalExpression.Combine(LogicalOperator.Or, terms);
    }

    private Condition? ParseAnd()
    {
        var first = ParseTerm();
        if (first is null)
            return null;
        var terms = new List<Condition> { first };
        while (Try(() => Accept(Concept.And) || IsSymbol(",") && ++_pos > 0 ? ParseTerm() : null) is { } next)
            terms.Add(next);
        _unbracketedAnd |= terms.Count > 1;
        return LogicalExpression.Combine(LogicalOperator.And, terms);
    }

    private Condition? ParseTerm()
    {
        Skip(Concept.Where, Concept.With, Concept.ConditionNoun);
        if (IsSymbol("("))
        {
            _pos++;
            var inner = ParseOr() ?? throw Unexpected();
            if (!IsSymbol(")"))
                throw new RequestException(DiagnosticCode.Grammar, "Tanda kurung belum ditutup.");
            _pos++;
            return inner;
        }
        if (ParseOperandAndOperator() is not { } parsed)
            return null;
        _lastOperand = parsed.Operand;
        var condition = Build(parsed.Operand, parsed.Op, parsed.Negated);
        return parsed.Op is Op.Null or Op.In or Op.Between or Op.Range ? condition : ParseMoreValues(condition, parsed);
    }

    /// <summary>
    /// "kotanya 'A' atau 'B' dan ...": the extra values belong to this column, so they bind tighter than AND.
    /// Only "= a OR = b" and "!= a AND != b" have one sensible reading; other combinations are refused.
    /// </summary>
    private Condition ParseMoreValues(Condition first, Predicate p)
    {
        bool negative = p.Negated || p.Op == Op.NotEqual;
        bool repeatable = p.Op is Op.Equal or Op.NotEqual or Op.Contains or Op.StartsWith or Op.EndsWith;
        var terms = new List<Condition> { first };
        while (Is(Concept.Or, Concept.And) && (At(1).Quoted is not null || At(1).Number is not null && At(2).Concept is not (Concept.Data or Concept.Top)))
        {
            if (!repeatable || Is(Concept.Or) == negative)
            {
                throw new RequestException(DiagnosticCode.Ambiguous,
                    $"Arti '{Current.Text} {At(1).Text}' di sini tidak jelas. Tulis kondisinya lengkap, atau pakai 'salah satu dari ...' / 'bukan salah satu dari ...'.");
            }
            _pos++;
            terms.Add(Build(p.Operand, p.Op, p.Negated));
        }
        return LogicalExpression.Combine(negative ? LogicalOperator.And : LogicalOperator.Or, terms);
    }

    private sealed record Predicate(Expression Operand, Op Op, bool Negated);

    private Predicate? ParseOperandAndOperator()
    {
        Skip();
        // "yang tidak punya email"
        if (Is(Concept.HasNo) && At(1).Columns.Count > 0)
        {
            _pos++;
            return new(ParseColumn()!, Op.Null, false);
        }
        Expression? operand = null;
        if (AtAggregate())
            operand = ParseAggregate();
        else if (Current.Columns.Count > 0)
        {
            var column = ParseColumn()!;
            operand = column;
            if (Is(Concept.High, Concept.Low) && At(1).Number is null)
            {
                operand = new AggregateExpression(Is(Concept.High) ? AggregateFunction.Max : AggregateFunction.Min, column);
                _pos++;
            }
        }
        else if (_lastOperand is not null && Current.Concept is not (Concept.BoundMax or Concept.BoundMin or Concept.High or Concept.Low))
            operand = _lastOperand; // "gaji lebih dari 5 juta dan kurang dari 10 juta"
        else if (_lastOperand is not null && At(1).Number is not null && At(2).Concept is not (Concept.Data or Concept.Top))
            operand = _lastOperand;
        if (operand is null)
            return null;

        bool explicitOperand = !ReferenceEquals(operand, _lastOperand);
        Skip(Concept.Where);
        if (ParseOperator() is { } op)
            return new(operand, op.Op, op.Negated);

        // No operator: "kode bagian 3", "nama 'Budi'", "nama Budi".
        bool text = KindOf(operand) == ColumnKind.Text;
        if (explicitOperand && (Current.Number is not null || Current.Quoted is not null || text && Current.IsUnknown))
            return new(operand, Current.Number is not null && At(1).Concept == Concept.Until ? Op.Range : Op.Equal, false);
        return null;
    }

    private (Op Op, bool Negated)? ParseOperator()
    {
        int start = _pos;
        bool negated = false;
        // "adalah lebih dari" = "lebih dari"; "bukan 5" = not equal.
        bool equal = Accept(Concept.Eq);
        if (Accept(Concept.Not))
            negated = true;
        Skip();
        var simple = Current.Concept switch
        {
            Concept.Gt => Op.Greater,
            Concept.Lt => Op.Less,
            Concept.Ge => Op.GreaterOrEqual,
            Concept.Le => Op.LessOrEqual,
            Concept.Eq => Op.Equal,
            Concept.Ne => Op.NotEqual,
            Concept.Between => Op.Between,
            Concept.In when At(1).Tables.Count == 0 => Op.In,
            Concept.Contains => Op.Contains,
            Concept.StartsWith => Op.StartsWith,
            Concept.EndsWith => Op.EndsWith,
            Concept.IsNull or Concept.IsNotNull => Op.Null,
            Concept.BoundMax or Concept.High when At(1).Number is not null || At(1).Quoted is not null => Op.LessOrEqual,
            Concept.BoundMin or Concept.Low when At(1).Number is not null || At(1).Quoted is not null => Op.GreaterOrEqual,
            Concept.From when At(1).Number is not null && At(2).Concept is Concept.Until => Op.Range,
            Concept.Until when At(1).Concept is not null => (Op?)null,
            _ => Current.Symbol switch
            {
                "=" => Op.Equal,
                "!=" or "<>" => Op.NotEqual,
                ">" => Op.Greater,
                ">=" => Op.GreaterOrEqual,
                "<" => Op.Less,
                "<=" => Op.LessOrEqual,
                _ => null,
            },
        };
        if (simple is { } op)
        {
            negated ^= Is(Concept.IsNotNull);
            _pos++;
            return (op, negated);
        }
        if (equal || negated)
            return (negated ? Op.NotEqual : Op.Equal, false);
        _pos = start;
        return null;
    }

    private static ColumnKind KindOf(SchemaModels.DatabaseSchema schema, Expression operand) => operand switch
    {
        AggregateExpression { Function: AggregateFunction.Min or AggregateFunction.Max, Argument: ColumnRef c } => schema.Find(c.Table)!.Find(c.Column)!.Kind,
        AggregateExpression => ColumnKind.Numeric,
        ColumnRef c => schema.Find(c.Table)!.Find(c.Column)!.Kind,
        _ => throw new InvalidOperationException(),
    };
    private ColumnKind KindOf(Expression operand) => KindOf(schema, operand);

    private Condition Build(Expression operand, Op op, bool negated)
    {
        switch (op)
        {
            case Op.Null:
                if (KindOf(operand) == ColumnKind.Text && operand is ColumnRef c)
                    Notes.Add($"'{c.Column}' kosong dibaca sebagai NULL. Teks kosong ('') adalah nilai yang berbeda.");
                return new NullCheckExpression(operand, negated);
            case Op.Between or Op.Range:
                var low = ParseValue(operand);
                if (!Accept(Concept.And, Concept.Until))
                    throw new RequestException(DiagnosticCode.MissingValue, "Rentang nilai belum lengkap. Contoh: gaji antara 3 juta dan 5 juta");
                var high = ParseValue(operand);
                if (low is NumberLiteral { Value: var a } && high is NumberLiteral { Value: var b } && a > b)
                    throw new RequestException(DiagnosticCode.InvalidValue, $"Rentang terbalik: {a.ToString(CultureInfo.InvariantCulture)} lebih besar dari {b.ToString(CultureInfo.InvariantCulture)}.");
                return new BetweenExpression(operand, low, high, negated);
            case Op.In:
                return new InExpression(operand, ParseList(operand), negated);
            case Op.Contains or Op.StartsWith or Op.EndsWith:
                if (KindOf(operand) != ColumnKind.Text)
                    throw new RequestException(DiagnosticCode.InvalidValue, $"Pencarian teks hanya untuk kolom teks, bukan {operand.Column()?.Column}.");
                var kind = op switch { Op.StartsWith => LikeKind.StartsWith, Op.EndsWith => LikeKind.EndsWith, _ => LikeKind.Contains };
                return new LikeExpression(operand, kind, ((StringLiteral)ParseValue(operand)).Value, negated);
        }
        var comparison = op switch
        {
            Op.Equal => negated ? ComparisonOperator.NotEqual : ComparisonOperator.Equal,
            Op.NotEqual => negated ? ComparisonOperator.Equal : ComparisonOperator.NotEqual,
            Op.Greater => negated ? ComparisonOperator.LessOrEqual : ComparisonOperator.Greater,
            Op.GreaterOrEqual => negated ? ComparisonOperator.Less : ComparisonOperator.GreaterOrEqual,
            Op.Less => negated ? ComparisonOperator.GreaterOrEqual : ComparisonOperator.Less,
            _ => negated ? ComparisonOperator.Greater : ComparisonOperator.LessOrEqual,
        };
        return new ComparisonExpression(operand, comparison, ParseValue(operand));
    }

    private List<Literal> ParseList(Expression operand)
    {
        bool parenthesis = IsSymbol("(");
        if (parenthesis)
            _pos++;
        var values = new List<Literal> { ParseValue(operand) };
        while (Try(() => (IsSymbol(",") && ++_pos > 0 && (Accept(Concept.And, Concept.Or) || true) || Accept(Concept.And, Concept.Or))
            && (Current.Number is not null && At(1).Concept is not (Concept.Data or Concept.Top) || Current.Quoted is not null || Current.IsUnknown && KindOf(operand) == ColumnKind.Text)
            ? ParseValue(operand) : null) is { } next)
        {
            values.Add(next);
        }
        if (parenthesis)
        {
            if (!IsSymbol(")"))
                throw new RequestException(DiagnosticCode.Grammar, "Tanda kurung belum ditutup.");
            _pos++;
        }
        return values;
    }

    private Literal ParseValue(Expression operand)
    {
        Skip(Concept.With, Concept.From);
        var kind = KindOf(operand);
        var name = operand.Column()?.Column ?? "jumlah data";
        var lexeme = Current;
        if (End)
            throw new RequestException(DiagnosticCode.MissingValue, $"Nilai untuk {name} belum ditulis.");

        if (kind == ColumnKind.Numeric)
        {
            if (lexeme.Number is not { } number)
                throw new RequestException(DiagnosticCode.InvalidValue, $"Kolom {name} berisi angka, tetapi nilainya '{lexeme.Text}'.");
            _pos++;
            return new NumberLiteral(number);
        }
        if (kind == ColumnKind.Temporal)
        {
            bool valid = lexeme.Quoted is { } date && (DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out _) && char.IsAsciiDigit(date[0]));
            if (!valid)
                throw new RequestException(DiagnosticCode.InvalidValue, $"Kolom {name} berisi tanggal. Tulis nilainya sebagai tahun-bulan-tanggal, misalnya 2024-01-31.");
            _pos++;
            return new StringLiteral(lexeme.Quoted!);
        }
        if (lexeme.Quoted is not null || lexeme.Number is not null)
        {
            _pos++;
            return new StringLiteral(lexeme.Quoted ?? lexeme.Text);
        }
        if (!lexeme.IsUnknown)
            throw new RequestException(DiagnosticCode.MissingValue, $"Nilai untuk {name} tidak jelas pada '{lexeme.Text}'. Tulis nilai teks di antara tanda kutip, misalnya 'Budi'.");
        var words = new List<string>();
        while (Current.IsUnknown)
            words.Add(_lexemes[_pos++].Text);
        var text = string.Join(' ', words);
        Notes.Add($"'{text}' dibaca sebagai nilai teks untuk {name}.");
        return new StringLiteral(text);
    }
}
