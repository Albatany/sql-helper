using MySQLPromptAssistant.Core.EntityRecognition;
using MySQLPromptAssistant.Core.Normalization;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.Grammar;

/// <summary>
/// Parses a request as a series of phrases: things to show, conditions, groups, order, limit. Their order is free, as it is in
/// both languages. Every lexeme must be used or be a known filler word; anything else is an error, so a request is never half understood.
/// </summary>
internal sealed partial class RequestParser(DatabaseSchema schema, EntityMatcher entities, VocabularyData vocabulary,
    Spelling spelling, List<Lexeme> lexemes, Language language)
{
    private readonly List<Lexeme> _lexemes = lexemes;
    private readonly List<string> _explicitJoins = [];
    private Draft _draft = null!;
    private int _pos;

    /// <summary>Still reading the list of things to show; the first clause after a noun ends it.</summary>
    private bool _showing;

    /// <summary>In the sorting clause: "nama siswa ... urut nama" means the name that is shown, also when another table has one.</summary>
    private bool _sorting;

    /// <summary>A new item may start here: at the beginning, or after "dan" or a comma.</summary>
    private bool _separated = true;

    /// <summary>"berapa ...", "how many ...": when nothing else is named, rows are counted.</summary>
    private bool _countRows;

    /// <summary>"siapa ...", "who ...": asks for people, not for the column that is mentioned.</summary>
    private bool _wholeRows;

    /// <summary>"5 teratas", "top 5": what follows "berdasarkan" is the ranking, not a group.</summary>
    private bool _top;
    private bool _followUp;

    /// <summary>The order of the last query. "Yang termurah" after "3 produk termahal" takes its place.</summary>
    private List<OrderByItem> _oldOrder = [];

    /// <summary>Columns named although all of them are shown already: "pegawai, nama dan gajinya saja" means only these.</summary>
    private readonly List<ColumnRef> _repeated = [];

    /// <summary>"total pesanan" where pesanan has a column called total.</summary>
    private Lexeme? _total;

    /// <summary>"cities where employees live", "kota tempat pegawai tinggal"</summary>
    private bool _places;

    public List<Wording> Notes { get; } = [];

    // ---- cursor ----

    private static readonly Lexeme EndOfInput = new("") { Symbol = "" };

    /// <summary>These narrow the rows or the columns; "batasi" and "limit" want a number.</summary>
    private static readonly string[] OnlyWords = ["hanya", "cukup", "cuma", "cuman", "khusus", "only", "just"];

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

    /// <summary>Skips filler words and the given concepts.</summary>
    private void Skip(params ReadOnlySpan<Concept> concepts)
    {
        while (Is(Concept.Noise) || Is(concepts))
            _pos++;
    }

    private void SkipFiller() => Skip(Concept.All, Concept.Data, Concept.ColumnNoun);

    /// <summary>Consumes "dan" or a comma, but only when <paramref name="next"/> holds after it.</summary>
    private bool AcceptSeparator(Func<bool> next, params ReadOnlySpan<Concept> words)
    {
        int start = _pos;
        bool separator = false;
        while (Accept(words))
            separator = true; // "and then"
        if (IsSymbol(","))
        {
            _pos++;
            separator = true;
            Accept(words);
        }
        Skip(Concept.ColumnNoun);
        if (separator && next())
            return true;
        _pos = start;
        return false;
    }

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
        _lexemes.RemoveAll(l => l.Concept == Concept.About);
        DropYesNo();
        Prepare();
        MoveTableFirst();
        var opening = _lexemes.FirstOrDefault(l => l.Concept is not Concept.Noise)?.Text.ToLowerInvariant() ?? "";
        _wholeRows = opening.StartsWith("siapa") || opening == "who";
        _draft = new Draft(schema, FindFromTable(), language);
        _showing = true;
        ParsePhrases();
        if (_draft.Items.Count == 0)
            _draft.Items.Add(new(_countRows ? new AggregateExpression(AggregateFunction.Count, new Star(_draft.From)) : new Star(_draft.From)));
        if (_repeated.Count > 0 && Says(["saja", .. OnlyWords]) && _draft.Items.All(i => i.Expression is Star))
            _draft.Items = [.. _repeated.Select(c => new SelectItem(c))];
        else
            Notes.AddRange(_repeated.Select(c => new Wording($"Kolom {c.Column} sudah termasuk.", $"The column {c.Column} is already included.")));
        DecideTotal();
        if (_draft is { Limit: not null, OrderBy.Count: 0, GroupBy.Count: 0 } && Says("top", "teratas"))
            RankTop();
        // "kota apa saja yang ada", "which cities are there", "cities where employees live": every city once
        if ((_places || Says("apa saja") || Says("mana") && Says("saja") || Says("what", "what are", "which") && Says("there", "are there", "do we have", "do you have"))
            && _draft is { Distinct: false, Limit: null, OrderBy.Count: 0, GroupBy.Count: 0, Items: [{ Expression: ColumnRef listed }] } && Info(listed) is { Kind: ColumnKind.Text, Unique: false, PrimaryKey: false }
            && !_draft.Conditions.Any(c => c.HasAggregate())) // "kota mana saja yang punya lebih dari 2 pegawai" is grouped, which shows each city once
        {
            _draft.Distinct = true;
            Notes.Add(new($"Nilai {listed.Column} yang sama ditampilkan sekali saja.", $"Each {listed.Column} is shown once."));
        }
        AddStarsForExplicitJoins();
        return Finish();
    }

    private void Prepare()
    {
        SplitOwners();
        ScoresAreNumbers();
        if (_lexemes.Find(l => l.Sales && l.Tables.Count == 1) is { } sales)
            Notes.Add(new($"'{sales.Text}' dibaca sebagai tabel {sales.Tables[0].Name}.", $"'{sales.Text}' is read as the table {sales.Tables[0].Name}."));
    }

    /// <summary>"ada pegawai yang belum punya email nggak?", "apakah ada ...": the rows themselves are the answer.</summary>
    private void DropYesNo()
    {
        int first = _lexemes.FindIndex(l => l.Concept is not (Concept.Noise or Concept.Show));
        if (first < 0 || _lexemes[first].Concept != Concept.Has)
            return;
        _lexemes.RemoveAt(first);
        while (first < _lexemes.Count && _lexemes[first].Concept is Concept.Not or Concept.Noise)
            _lexemes.RemoveAt(first); // "ada tidak pegawai yang ..."
        while (_lexemes.Count > 0 && _lexemes[^1].Concept is Concept.Not or Concept.Noise)
            _lexemes.RemoveAt(_lexemes.Count - 1);
    }

    /// <summary>"berapa jumlahnya" after a list of products counts them, even when another table has a column called jumlah.</summary>
    private void CountInsteadOfForeignColumn()
    {
        int named = _lexemes.FindIndex(l => l.Columns.Count > 0);
        if (named < 0 || _lexemes.Where((_, i) => i != named).Any(l => l.Concept is not (Concept.Noise or Concept.Calculate or Concept.Show or Concept.Eq)))
            return;
        var word = WordForms.Light(_lexemes[named].Text.ToLowerInvariant()).Last();
        if (vocabulary.Find(word)?.Concept is Concept.Jumlah or Concept.Count && _lexemes[named].Columns.All(c => !_draft.Expressions().Any(e => e.Table() == c.Table.Name)))
            _lexemes[named] = new(_lexemes[named].Text) { Concept = Concept.Count };
    }

    private SelectQuery Finish()
    {
        var query = _draft.ToQuery();
        var filtered = query.Where.Terms().OfType<ExistsExpression>().Where(e => e is { Negated: false, Filter: not null }).ToList();
        foreach (var count in query.Items.Select(i => i.Expression).Concat(query.Where.Expressions()).OfType<RelatedAggregate>())
        {
            if (count.Aggregate.Filter is null && filtered.Any(e => e.Key.IsSameAs(count.Key)))
                Notes.Add(new($"Semua {count.Key.Table} ikut dihitung, bukan hanya yang memenuhi syarat itu.", $"All {count.Key.Table} are counted, not only those that meet the condition."));
        }
        return query;
    }

    private bool Says(params string[] words) => _lexemes.Any(l => words.Contains(l.Text.ToLowerInvariant()));

    /// <summary>"top 3 salaries" are the highest ones. "top 3 employees" does not say what they are best at.</summary>
    private void RankTop()
    {
        var numbers = _draft.Items.Select(i => i.Expression).OfType<ColumnRef>().Where(c => Info(c) is { Kind: ColumnKind.Numeric, IsBoolean: false } i && !schema.IsKey(c.Table, i)).ToList();
        if (numbers is [var column])
            _draft.OrderBy.Add(new(column, true));
        else
            Notes.Add(new("Belum disebut diurutkan menurut apa, jadi barisnya bisa yang mana saja. Tambahkan, misalnya, 'berdasarkan ... tertinggi'.",
                "Nothing says what to rank by, so these can be any rows. Add, for example, 'by highest ...'."));
    }

    /// <param name="inferred">The request only points back to the last query ("rata-rata gajinya berapa"), so the user is told that it goes on.</param>
    public SelectQuery ParseFollowUp(SelectQuery previous, bool inferred)
    {
        bool substitutes = _lexemes.RemoveAll(l => l.Concept == Concept.About) > 0;
        Prepare();
        _followUp = true;
        _draft = Draft.FromQuery(schema, previous, language);
        _oldOrder = [.. _draft.OrderBy];
        CountInsteadOfForeignColumn();
        if (inferred && _draft.Conditions.Count > 0)
            Notes.Add(new("Kondisi query terakhir tetap dipakai. Untuk mulai dari awal, sebutkan nama tabelnya.", "The conditions of the last query still apply. To start anew, name the table."));

        bool adds = _lexemes.TakeWhile(l => l.Concept is Concept.Noise or Concept.And or Concept.Then).Any(l => l.Concept == Concept.And || l.Text.ToLowerInvariant() is "juga" or "also");
        Skip(Concept.And, Concept.Then);
        substitutes |= Is(Concept.Where) && Current.Text.ToLowerInvariant() is "kalau" or "if" && IsValue(At(1));
        if (Is(Concept.HasNo) && Current.Text.ToLowerInvariant() is "tanpa" or "without")
            _lexemes[_pos] = Current with { Concept = Concept.Except }; // "tanpa gaji" leaves out a column that is shown
        if (substitutes)
        {
            ParseSubstitution();
        }
        else if (Accept(Concept.Or))
        {
            var or = ParseOr() ?? throw Unexpected();
            if (_draft.Conditions.Count == 0 || or.HasAggregate() || _draft.Conditions.Any(c => c.HasAggregate()))
            {
                throw new RequestException(DiagnosticCode.Ambiguous, "Belum ada kondisi yang bisa digabung dengan ATAU.",
                    "There is no condition yet that can be combined with OR.");
            }
            var both = LogicalExpression.Combine(LogicalOperator.Or, LogicalExpression.Combine(LogicalOperator.And, _draft.Conditions), or);
            _draft.Conditions.Clear();
            _draft.Add(both);
        }

        // "highest first", "yang tertinggi dulu": the same columns in another order.
        int ranking = Is(Concept.Where) ? 1 : 0;
        bool sorts = At(ranking).Concept is Concept.High or Concept.Low && At(ranking + 1).Concept == Concept.Top;
        if (sorts)
            _pos += ranking;
        // "tampilkan namanya saja", "berapa jumlahnya": the same rows, but something else is shown of them.
        var shown = _draft.Items;
        bool replaces = !adds && !substitutes && !sorts && (inferred || Is(Concept.Show, Concept.Calculate) || Is(Concept.Limit) && At(1).Number is null || IsAggregateWord(Current.Concept));
        if (replaces)
            _draft.Items = [];
        if (replaces || adds && !LooksLikeCondition())
            _showing = _separated = true;
        ParsePhrases();
        if (replaces)
            ShowInstead(shown);
        DecideTotal();
        AddStarsForExplicitJoins();
        return Finish();
    }

    private void ParsePhrases()
    {
        while (true)
        {
            SkipFiller();
            if (End)
                return;
            if (Current.Symbol is "," or "." or ";" || Is(Concept.And, Concept.Then, Concept.Beserta))
            {
                // "... beserta nama bagiannya" adds to what is shown, even after a condition.
                _showing |= Is(Concept.Beserta);
                _separated = true;
                _pos++;
                continue;
            }
            if (_showing && _separated && ParseSharedColumn() || ParseClause())
                continue;
            if (_showing && _separated && ParseItem())
            {
                _separated = false;
                continue;
            }
            // "how many employees are in each department", "what their names are", "who are the 3 newest employees"
            if (Is(Concept.Has) && At(1).Concept == Concept.GroupBy
                || Is(Concept.Eq) && (_lexemes.Skip(_pos + 1).All(l => l.Concept is Concept.Noise) || At(1).Concept is Concept.GroupBy or Concept.Calculate or Concept.OrderBy or Concept.In or Concept.From || _draft.Items.Count == 0 && !_followUp)
                // "how many employees does each department have", "the last 10 employees hired"
                || At(1) == EndOfInput && (Is(Concept.Has, Concept.Happened) && _draft.GroupBy.Count > 0 || Is(Concept.Happened) && _draft.OrderBy.Any(o => KindOf(o.Expression) == ColumnKind.Temporal)))
            {
                _pos++;
                continue;
            }
            // "how many employees were hired each year", "yang masuk per tahun"
            int did = Is(Concept.Eq, Concept.Where) ? 1 : 0;
            if (At(did).Concept == Concept.Happened && At(did + 1).Concept == Concept.GroupBy)
            {
                _pos += did + 1;
                continue;
            }
            // "kota apa saja yang ada"
            if (Is(Concept.Where) && At(1).Concept == Concept.Has && At(2) == EndOfInput)
            {
                _pos += 2;
                continue;
            }
            // "total salary per city, only cities with more than 2 employees"
            if (At(1).Concept is Concept.With or Concept.Where or Concept.Has && _draft.GroupBy.Any(g => Current.Columns.Any(c => g == new ColumnRef(c.Table.Name, c.Column.Name))))
            {
                _pos++;
                continue;
            }
            // "name of active products": naming the queried table once more adds nothing.
            if (IsTable(Current) && Current.Tables.Any(t => t.Name == _draft.From) && _draft.Items.Count > 0 && !_separated)
            {
                _pos++;
                continue;
            }
            // "total gaji yang dibayar tiap bagian", "total salary paid per department": the verb says gaji once more
            if (!_separated && _draft.Items is [.., { Expression: var last }] && last.Column() is { } same && (Is(Concept.Where) ? 1 : 0) is var verb
                && At(verb).Columns.Any(c => c.Table.Name == same.Table && c.Column.Name == same.Column) && (At(verb + 1) == EndOfInput || At(verb + 1).Concept is Concept.GroupBy))
            {
                _pos += verb + 1;
                continue;
            }
            // "cities where employees live", "kota tempat pegawai tinggal"
            if (!_separated && _draft.Items is [{ Expression: ColumnRef }] && (Is(Concept.Where) || Current.Text.Equals("tempat", StringComparison.OrdinalIgnoreCase))
                && IsTable(At(1)) && OneTable(At(1)).Name == _draft.From && _lexemes.Skip(_pos + 2).All(l => l.Concept is Concept.Noise))
            {
                _pos = _lexemes.Count;
                _places = true;
                continue;
            }
            throw Unexpected();
        }
    }

    /// <summary>A clause before the noun is an adjective ("paid orders"); one after it ends the list of things to show.</summary>
    private bool ClauseRead()
    {
        _showing &= _draft.Items.Count == 0;
        _separated = _draft.Items.Count == 0;
        return true;
    }

    private bool ParseClause()
    {
        switch (Current.Concept)
        {
            case Concept.Show:
                _pos++;
                return true;
            case Concept.Calculate:
                return ParseCalculate();
            case Concept.Add:
                return ParseAdd();
            case Concept.Remove:
                return ParseRemove();
            case Concept.Replace:
                return ParseReplace();
            case Concept.Reverse:
                return ParseReverse();
        }
        if (ParseLimit())
            return true;
        if (ParseExcept() || ParseRanking() || ParseWhere())
            return ClauseRead();
        switch (Current.Concept)
        {
            case Concept.GroupBy or Concept.By:
                return ParseGroup() && ClauseRead();
            case Concept.OrderBy or Concept.Desc or Concept.Asc or Concept.High or Concept.Low:
                return ParseOrderClause() && ClauseRead();
            case Concept.JoinInner or Concept.JoinLeft or Concept.JoinRight:
                return ParseJoin();
            case Concept.Including:
                return ParseIncluding();
            case Concept.From or Concept.In:
                return ParseFrom();
            case Concept.Distinct:
                _pos++;
                _draft.Distinct = true;
                return true;
            case Concept.Top when _draft.Limit is not null:
                _pos++; // "10 pegawai pertama"
                return _top = true;
            case Concept.Where when _draft.Items.Count == 0 && !_followUp:
                _pos++; // "which department ...", "who ..."
                return true;
            case Concept.With:
                return ParseWith();
            default:
                return false;
        }
    }

    /// <summary>"dengan nama bagian" adds a column, "dengan left join" a join type.</summary>
    private bool ParseWith()
    {
        _pos++;
        SkipFiller();
        if (Is(Concept.JoinInner, Concept.JoinLeft, Concept.JoinRight, Concept.Distinct, Concept.OrderBy, Concept.Limit))
            return true;
        if (Current.Columns.Count == 0 && !AtAggregate())
            return false;
        return _showing = _separated = true;
    }

    // ---- which table ----

    private static bool IsTable(Lexeme l) => l.Tables.Count > 0 && l.Columns.Count == 0;

    /// <summary>"urutkan pegawai berdasarkan gaji" reads as "pegawai, urutkan berdasarkan gaji".</summary>
    private void MoveTableFirst()
    {
        int verb = _lexemes.FindIndex(l => l.Concept is not Concept.Noise);
        if (verb < 0 || _lexemes[verb].Concept is not (Concept.OrderBy or Concept.GroupBy or Concept.Limit or Concept.JoinInner))
            return;
        int table = verb + 1;
        while (table < _lexemes.Count && _lexemes[table].Concept is Concept.Noise or Concept.All or Concept.Data)
            table++;
        if (table >= _lexemes.Count || _lexemes[table].Tables.Count == 0)
            return;
        // "tiap bagian ada berapa pegawai" starts with its grouping and is fine as it is.
        if (_lexemes[verb].Concept == Concept.GroupBy && _lexemes.Any(l => IsAggregateWord(l.Concept)))
            return;
        (_lexemes[verb], _lexemes[table]) = (_lexemes[table] with { Columns = [] }, _lexemes[verb]);
        if (_lexemes[table].Concept == Concept.JoinInner && _lexemes.ElementAtOrDefault(table + 1)?.Concept is Concept.With or Concept.And)
            _lexemes.RemoveAt(table + 1);
    }

    public static bool IsAggregateWord(Concept? concept) =>
        concept is Concept.Count or Concept.Jumlah or Concept.Sum or Concept.Avg or Concept.Calculate or Concept.High or Concept.Low;

    /// <summary>In "gaji pegawai Budi" the name belongs to pegawai: a salary cannot be 'Budi'.</summary>
    private void SplitOwners()
    {
        for (int i = _lexemes.Count - 2; i >= 0; i--)
        {
            var l = _lexemes[i];
            if (!IsValue(_lexemes[i + 1]) || l.Columns.Count == 0 || !l.Columns.All(c => c is { WithTable: true, TableFirst: false } && c.Column.Kind != ColumnKind.Text))
                continue;
            int space = l.Text.LastIndexOf(' ');
            _lexemes[i] = new(l.Text[..space]) { Columns = [.. l.Columns.Select(c => c with { WithTable = false })] };
            _lexemes.Insert(i + 1, new(l.Text[(space + 1)..]) { Tables = [.. l.Columns.Select(c => c.Table).Distinct()] });
        }
    }

    /// <summary>In "siswa dengan nilai tertinggi" a nilai stands for the only number it holds, its skor.</summary>
    private void ScoresAreNumbers()
    {
        for (int i = 0; i + 1 < _lexemes.Count; i++)
        {
            if (!IsTable(_lexemes[i]) || _lexemes[i + 1].Concept is not (Concept.High or Concept.Low or Concept.Avg) || !entities.IsScore(_lexemes[i].Text))
                continue;
            var table = OneTable(_lexemes[i]);
            if (Amounts(table.Name) is not [var amount])
                continue;
            _lexemes[i] = _lexemes[i] with { Columns = [new(table, table.Find(amount)!, 0)] };
            Notes.Add(new($"'{_lexemes[i].Text}' dibaca sebagai kolom {amount}.", $"'{_lexemes[i].Text}' is read as the column {amount}."));
        }
    }

    private enum Role { Plain, Group, Counted, Related, Labelled, Included }

    /// <summary>The table whose rows are listed. Tables that are only counted, grouped by or used in a condition are not candidates.</summary>
    private string FindFromTable()
    {
        var tables = Enumerable.Range(0, _lexemes.Count).Where(i => IsTable(_lexemes[i]))
            .Select(i => (Index: i, Role: RoleOf(i), OneTable(_lexemes[i]).Name)).ToList();
        // "total terjual", "sold this month": the verb tells what happened, but not to what
        if (!_wholeRows && tables.Count > 0 && tables.TrueForAll(t => _lexemes[t.Index] is { Sales: false } l && vocabulary.IsPurchase(l.Text.ToLowerInvariant())))
        {
            var verb = _lexemes[tables[0].Index].Text;
            throw new RequestException(DiagnosticCode.MissingTable, $"'{verb}' saja belum cukup. Tulis juga nama tabel yang dicari.", $"'{verb}' alone is not enough. Name the table you are looking for too.");
        }
        var plain = tables.Where(t => t.Role == Role.Plain).ToList();
        var counted = tables.Where(t => t.Role == Role.Counted).ToList();
        var related = tables.Where(t => t.Role == Role.Related).ToList();
        bool grouped = _lexemes.Any(l => l.Concept is Concept.GroupBy or Concept.By);

        // The columns asked for come before the first condition. "rata-rata gaji" is a calculation, not a column of the rows.
        int end = _lexemes.FindIndex(l => l.Concept is Concept.Where or Concept.With or Concept.Has or Concept.HasNo);
        var asked = _lexemes.Take(end <= 0 ? _lexemes.Count : end).Where((l, i) => l.Columns.Count > 0 && (i == 0 || !IsAggregateWord(_lexemes[i - 1].Concept))
            && !(i + 1 < _lexemes.Count && IsValue(_lexemes[i + 1]))).ToList(); // "di kota 'Jakarta'" is a condition
        bool Owns(string table) => asked.Any(l => PreferBaseTables(l.Columns).Any(c => c.Table.Name == table));
        // "nama bagian yang pegawainya bergaji ..." lists every department once, "nama bagian pegawai" the one of every employee.
        var columns = asked.SelectMany(l => PreferBaseTables(l.Columns)).ToList();
        var listed = columns.Count > 0 && columns.All(c => c.Table == columns[0].Table && (c.WithTable || entities.NamesTable(c.Table, c.Column))) ? columns[0].Table.Name : null;
        string? OwningParent(string child) => schema.Tables.Select(t => t.Name).FirstOrDefault(p => schema.Keys(child, p).Count > 0 && Owns(p) && !Owns(child));

        if (counted.Count > 0 && (plain.Count == 0 || counted[0].Index < plain[0].Index))
        {
            // "nama pelanggan dan jumlah pesanannya" lists customers; "jumlah pesanan per pelanggan" counts orders.
            return grouped ? counted[0].Name : OwningParent(counted[0].Name) ?? counted[0].Name;
        }
        if (plain.Count > 1)
        {
            var owners = plain.Where(t => Owns(t.Name)).Select(t => t.Name).Distinct().ToList();
            if (owners.Count == 1)
                return owners[0];
            var from = plain.FirstOrDefault(t => t.Index > 1 && (end <= 0 || t.Index < end) && _lexemes[t.Index - 1].Concept == Concept.From && !IsTable(_lexemes[t.Index - 2]));
            return from.Name ?? plain[0].Name;
        }
        if (plain.Count == 1)
        {
            int at = plain[0].Index;
            bool inCondition = end > 0 && at > end || at > 0 && IsValue(_lexemes[at - 1]); // "in the 'Finance' department"
            return (inCondition ? listed : null) ?? plain[0].Name;
        }
        if (related.Count > 0)
        {
            // "kota dengan pegawai terbanyak" counts employees per city; "siapa yang punya 3 pesanan" lists customers.
            var child = related[0].Name;
            if (Owns(child))
                return child;
            if (listed is not null)
                return listed; // "product names ordered this month"
            var parents = schema.Tables.Select(t => t.Name).Where(p => schema.Keys(child, p).Count > 0).ToList();
            if (_wholeRows)
            {
                // "siapa yang belum punya bagian" looks for whoever would have one
                var people = schema.Tables.Where(t => LabelColumn(t) is not null && (parents.Contains(t.Name) || schema.Keys(t.Name, child).Count > 0)).Select(t => t.Name).ToList();
                if (people.Count > 1)
                {
                    throw new RequestException(DiagnosticCode.MissingTable, $"Siapa yang dicari tidak jelas. Sebutkan juga tabelnya: {string.Join(" atau ", people)}.",
                        $"It is not clear who is meant. Name their table too: {string.Join(" or ", people)}.");
                }
                parents = people.Count == 1 ? people : parents;
            }
            return OwningParent(child) ?? (parents.Count == 1 ? parents[0] : child);
        }

        // No table named: take the one that has every mentioned column, if there is exactly one.
        var mentions = _lexemes.Where(l => l.Columns.Count > 0).Select(l => l with { Columns = PreferBaseTables(l.Columns) }).ToList();
        // A table name with a typing error is the likeliest reason for not finding one.
        if (tables.Count == 0 && _lexemes.FirstOrDefault(l => l.IsUnknown && !l.IsName && spelling.Correct(l.Text) is { } known && spelling.IsName(known)) is { } misspelled)
            throw UnknownWord(misspelled);
        if (mentions.Count == 0)
        {
            // "who works in the Finance department" asks for the rows that point to it, not for the department.
            if (tables.Count > 0 && (_wholeRows || Says("orang", "people", "persons")))
            {
                var people = schema.Tables.Select(t => t.Name).Where(t => schema.Keys(t, tables[0].Name).Count > 0).ToList();
                if (people.Count == 1)
                    return people[0];
            }
            else if (tables.Count > 0)
                return tables[0].Name;
            if (tables.Count > 0)
            {
                throw new RequestException(DiagnosticCode.MissingTable, $"Siapa yang dicari tidak jelas. Sebutkan juga tabelnya, misalnya '{tables[0].Name}'.",
                    $"It is not clear who is meant. Name their table too, for example '{tables[0].Name}'.");
            }
            if (_lexemes.FirstOrDefault(l => l.Tables.Count > 0) is { } both)
                return OneTable(both).Name;
            if (_lexemes.SelectMany(l => l.Values).Select(v => v.Table.Name).Distinct().ToList() is [var only])
                return only;
            if (_lexemes.FirstOrDefault(l => l.IsUnknown) is { } unknown)
                throw UnknownWord(unknown);
            // "siapa yang paling lama bekerja": only one table has a date
            var hints = _lexemes.Where(l => l.ImpliedColumn is not (null or "@name")).ToList();
            if (hints.Count > 0 && schema.Tables.Where(t => hints.All(h => t.Columns.Any(c => h.ImpliedColumn![0] == '@' ? c.Kind == ColumnKind.Temporal : c.Kind == ColumnKind.Numeric && entities.HasWord(c, h.ImpliedColumn)))).ToList() is [var fits])
            {
                Notes.Add(new($"'{hints[0].Text}' hanya cocok dengan tabel {fits.Name}.", $"'{hints[0].Text}' only fits the table {fits.Name}."));
                return fits.Name;
            }
            var names = string.Join(", ", schema.Tables.Select(t => t.Name));
            throw new RequestException(DiagnosticCode.MissingTable, $"Tabel belum disebut. Tabel yang ada: {names}.", $"No table is named. The tables are: {names}.");
        }
        var common = schema.Tables.Where(t => mentions.All(m => m.Columns.Any(c => c.Table == t))).ToList();
        if (common.Count == 1)
            return common[0].Name;
        if (common.Count == 0 && mentions.FirstOrDefault(m => m.Columns.DistinctBy(c => c.Table).Count() == 1) is { } unique)
            return unique.Columns[0].Table.Name;
        var first = common.Count > 1 ? mentions[0] : mentions.First(m => m.Columns.Count > 1);
        throw AmbiguousColumn(first, common.Count > 1 ? first.Columns.Where(c => common.Contains(c.Table)) : first.Columns);
    }

    /// <summary>What a table name does in the sentence, judged by its neighbours.</summary>
    private Role RoleOf(int i)
    {
        int Before(int index)
        {
            do
                index--;
            while (index >= 0 && _lexemes[index].Concept is Concept.Noise or Concept.All or Concept.Data or Concept.ColumnNoun);
            return index;
        }
        Lexeme Get(int index) => index >= 0 && index < _lexemes.Count ? _lexemes[index] : EndOfInput;
        // "terbanyak", "paling banyak", "most": ranks by number of rows, unless a column or a number follows.
        bool Most(int index) => OfQuantity(Get(index)) && Get(index + 1).Number is null && Get(index + 1).Columns.Count == 0;

        // "termasuk bagian yang belum punya pegawai" only decides the kind of join.
        if (_lexemes.Take(i).Any(l => l.Concept == Concept.Including))
            return Role.Included;
        // "siapa yang memesan bulan ini" asks for whoever ordered, not for the orders.
        int before = Before(i), earlier = Before(before);
        bool summed = Get(before).Concept is Concept.Count or Concept.Jumlah or Concept.Sum or Concept.Calculate;
        if (_lexemes[i].Verb && !(summed && _lexemes[i].Sales)) // "total belanja" is a noun
            return Role.Related;
        if (IsValue(Get(i + ValueAfter(i, out _))) || IsValue(Get(before)) && Get(earlier).Columns.Count == 0 && !IsComparison(Get(earlier))
            || Get(i + 1).Number is not null && Get(before).Concept is Concept.From or Concept.In)
            return Role.Labelled;
        if (Get(before).Concept is Concept.GroupBy or Concept.By)
            return Role.Group;
        if (Get(before).Concept is Concept.Has or Concept.HasNo || Get(before).Number is not null && (IsComparison(Get(earlier)) || Get(earlier).Concept == Concept.Has)
            || Most(before) || Most(i + 1) || _wholeRows && Get(before).Concept == Concept.Happened) // "siapa yang belum masuk bagian"
            return Role.Related;
        return summed ? Role.Counted : Role.Plain;
    }

    /// <summary>Where a value would stand after a table name: "bagian 'Keuangan'", "department is not 'Finance'".</summary>
    private int ValueAfter(int index, out bool negated)
    {
        int next = 1;
        negated = false;
        while (_lexemes.ElementAtOrDefault(index + next) is { } l && (l.Concept is Concept.Eq or Concept.Not or Concept.Ne || l.Symbol is "=" or "!=" or "<>"))
        {
            negated ^= l.Concept is Concept.Not or Concept.Ne || l.Symbol is "!=" or "<>";
            next++;
        }
        return next;
    }

    private static bool IsValue(Lexeme l) => l.Quoted is not null || l.IsName;

    private static bool IsComparison(Lexeme l) => l.Symbol is "=" or "!=" or "<>" or ">" or ">=" or "<" or "<="
        || l.Concept is Concept.Gt or Concept.Ge or Concept.Lt or Concept.Le or Concept.BoundMin or Concept.BoundMax or Concept.Eq or Concept.Ne;

    /// <summary>A view repeats the columns of its tables, so it is used only when it is named or has no alternative.</summary>
    private static IReadOnlyList<ColumnMatch> PreferBaseTables(IReadOnlyList<ColumnMatch> columns) =>
        columns.Any(c => !c.Partial) && columns.Any(c => c.Partial) ? PreferBaseTables([.. columns.Where(c => !c.Partial)])
        : columns.Any(c => !c.Table.IsView) ? [.. columns.Where(c => !c.Table.IsView)] : columns;

    private static TableInfo OneTable(Lexeme l)
    {
        if (l.Tables.Count == 1)
            return l.Tables[0];
        var names = l.Tables.Select(t => t.Name).ToList();
        throw new RequestException(DiagnosticCode.AmbiguousTable,
            $"'{l.Text}' bisa berarti tabel {string.Join(" atau ", names)}. Tulis nama tabelnya dengan lengkap.",
            $"'{l.Text}' can mean the table {string.Join(" or ", names)}. Write the full table name.");
    }

    private TableInfo TakeTable()
    {
        var table = OneTable(Current);
        _pos++;
        return table;
    }

    // ---- columns ----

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
        Skip(Concept.From, Concept.All);
        if (IsTable(Current) && !IsValue(At(1)) && options.Where(c => Current.Tables.Contains(c.Table)).ToList() is { Count: > 0 } owned)
        {
            options = owned;
            _pos++;
        }
        else
        {
            _pos = start;
        }
        return Resolve(lexeme, options);
    }

    private ColumnRef Resolve(Lexeme lexeme, IReadOnlyList<ColumnMatch> options)
    {
        var used = _draft.Expressions().Select(e => e.Table()).Concat(_draft.Joins.Keys).ToHashSet();
        foreach (var group in new[]
        {
            options.Where(c => _sorting && _draft.Items.Any(i => i.Expression == new ColumnRef(c.Table.Name, c.Column.Name))),
            options.Where(c => c.Table.Name == _draft.From),
            PreferBaseTables([.. options.Where(c => used.Contains(c.Table.Name))]),
            PreferBaseTables([.. options.Where(c => _lexemes.Any(l => IsTable(l) && l.Tables.Contains(c.Table)))]),
            PreferBaseTables(options),
        })
        {
            var ranked = group.OrderBy(c => c.Rank).ToList();
            if (ranked.Count == 0)
                continue;
            // A worse-ranked match in the same table loses; matches in different tables are a real ambiguity.
            var best = ranked.Where(c => c.Rank == ranked[0].Rank || c.Table != ranked[0].Table).ToList();
            if (best.Count > 1)
                throw AmbiguousColumn(lexeme, best);
            var (table, column) = (best[0].Table.Name, best[0].Column.Name);
            if (best[0].Partial)
                Notes.Add(new($"'{lexeme.Text}' dibaca sebagai kolom {column}.", $"'{lexeme.Text}' is read as the column {column}."));
            // "name" of a table that nobody mentioned: next to the rows listed it is a reading worth telling, further away a wild guess.
            if (table != _draft.From && !best[0].WithTable && !used.Contains(table) && !_lexemes.Any(l => l.Tables.Any(t => t.Name == table)))
            {
                if (schema.Keys(table, _draft.From).Count + schema.Keys(_draft.From, table).Count == 0 && !entities.NamesTable(best[0].Table, best[0].Column))
                {
                    throw new RequestException(DiagnosticCode.AmbiguousColumn, $"Tabel {_draft.From} tidak punya kolom '{lexeme.Text}', yang punya adalah {table}. Sebutkan tabelnya jika itu yang dimaksud, misalnya {table}.{column}.",
                        $"{_draft.From} has no column '{lexeme.Text}', but {table} has one. Name the table if you mean that one, for example {table}.{column}.");
                }
                Notes.Add(new($"'{lexeme.Text}' diambil dari tabel {table}.", $"'{lexeme.Text}' is taken from the table {table}."));
            }
            return new(table, column);
        }
        throw new InvalidOperationException();
    }

    private ColumnInfo Info(ColumnRef c) => schema.Find(c.Table)!.Find(c.Column)!;

    private ColumnKind KindOf(Expression operand) => operand switch
    {
        AggregateExpression { Function: AggregateFunction.Min or AggregateFunction.Max, Argument: ColumnRef c } => Info(c).Kind,
        ColumnRef c => Info(c).Kind,
        _ => ColumnKind.Numeric,
    };

    /// <summary>The column that names a row: the only text column, or the only one called nama, judul, name or title.</summary>
    private ColumnRef? LabelColumn(TableInfo table)
    {
        var text = table.Columns.Where(c => c.Kind == ColumnKind.Text && c.Values.Count == 0).ToList();
        if (text.Count != 1)
            text = [.. text.Where(c => entities.HasWord(c, "nama", "judul", "title"))];
        return text.Count == 1 ? new(table.Name, text[0].Name) : null;
    }

    /// <summary>The date column a period applies to when none is named: "pegawai yang masuk tahun 2020", "pesanan bulan ini".</summary>
    private ColumnRef? DateColumn(string? verb, string? of = null)
    {
        var table = of ?? _draft.From;
        var dates = schema.Find(table)!.Columns.Where(c => c.Kind == ColumnKind.Temporal && c.BaseType != "time").ToList();
        // Without a verb, a date the query already filters on is meant: "bagaimana dengan bulan lalu".
        var named = verb is null
            ? dates.Where(d => _draft.Conditions.SelectMany(c => c.Expressions()).Contains(new ColumnRef(table, d.Name))).ToList()
            : dates.Where(c => entities.NamesDate(verb.ToLowerInvariant(), c)).ToList();
        if (named.Count > 0)
            dates = named;
        if (dates.Count > 1)
        {
            // Of orders(order_date, shipped_date, created_at, updated_at), "orders this month" means the first.
            Prefer(c => !entities.HasWord(c, "updated", "modified", "deleted", "diubah", "diperbarui", "dihapus"));
            Prefer(c => entities.NamesOwnDate(schema.Find(table)!, c));
            Prefer(c => !entities.HasWord(c, "created", "dibuat"));
            if (dates.Count == 1)
                Notes.Add(new($"Waktunya menurut kolom {dates[0].Name}.", $"The time is that of the column {dates[0].Name}."));
        }
        if (dates.Count > 1)
        {
            var names = dates.Select(c => c.Name).ToList();
            throw new RequestException(DiagnosticCode.AmbiguousColumn,
                $"Tanggal yang mana? Kolom yang ada: {string.Join(", ", names)}. Sebutkan salah satunya.",
                $"Which date? The columns are: {string.Join(", ", names)}. Name one of them.");
        }
        return dates.Count == 1 ? new(table, dates[0].Name) : null;

        void Prefer(Func<ColumnInfo, bool> likely)
        {
            if (dates.Where(likely).ToList() is { Count: > 0 } better)
                dates = better;
        }
    }

    /// <summary>"shipped" for shipped_at: the date that the word itself names.</summary>
    private ColumnRef? Moment(Lexeme word, string table) =>
        schema.Find(table)!.Columns.FirstOrDefault(c => entities.NamesDate(word.Text.ToLowerInvariant(), c)) is { } date ? new(table, date.Name) : null;

    /// <summary>The column behind "termurah", "newest" or "alphabetically".</summary>
    private ColumnRef? ImpliedColumn(string hint)
    {
        if (hint == "@date")
            return DateColumn(null);
        var table = schema.Find(_draft.From)!;
        if (hint == "@name")
            return LabelColumn(table);
        if (hint == "@birth")
            return table.Columns.Where(c => c.Kind == ColumnKind.Temporal && entities.HasWord(c, "lahir", "birth", "birthday", "birthdate", "born", "dob")).ToList() is [var birth] ? new(table.Name, birth.Name) : null;
        var columns = table.Columns.Where(c => c.Kind == ColumnKind.Numeric && entities.HasWord(c, hint) && !schema.IsKey(table.Name, c)).ToList();
        // "stok" and "stok_minimum": the shorter name is the thing itself.
        if (columns.Count > 1)
            columns = [.. columns.Where(c => c.Name.Length == columns.Min(o => o.Name.Length))];
        return columns.Count == 1 ? new(table.Name, columns[0].Name) : null;
    }

    // ---- errors ----

    private static RequestException AmbiguousColumn(Lexeme l, IEnumerable<ColumnMatch> options)
    {
        var names = options.Select(c => $"{c.Table.Name}.{c.Column.Name}").ToList();
        return new(DiagnosticCode.AmbiguousColumn,
            $"'{l.Text}' bisa berarti {string.Join(" atau ", names)}. Tulis lengkap, misalnya {names[0]}.",
            $"'{l.Text}' can mean {string.Join(" or ", names)}. Write it in full, for example {names[0]}.");
    }

    private RequestException UnknownWord(Lexeme l)
    {
        if (l.IsName)
            return ValueWithoutColumn(l);
        var name = entities.Suggest(l.Text);
        var (id, en) = spelling.Correct(l.Text) is { } known ? ($" Apakah maksudnya '{known}'?", $" Did you mean '{known}'?") : ("", "");
        return new(DiagnosticCode.UnknownWord,
            $"Kata '{l.Text}' tidak dikenal." + (name is null ? $"{id} Jika itu nilai teks, tulis di antara tanda kutip: '{l.Text}'." : $" Apakah maksudnya '{name}'?"),
            $"The word '{l.Text}' is not known." + (name is null ? $"{en} If it is a text value, put it between quotes: '{l.Text}'." : $" Did you mean '{name}'?"))
        { Word = l.Text };
    }

    /// <summary>"pegawai di Jakarta": only the rows could tell which column holds that value, and rows are never read.</summary>
    private RequestException ValueWithoutColumn(Lexeme l)
    {
        // In "orders from customers in 'Jakarta'" it is the customers who are there.
        var table = _lexemes.TakeWhile(o => !ReferenceEquals(o, l)).LastOrDefault(IsTable)?.Tables[0] ?? (_draft is null ? null : schema.Find(_draft.From));
        var texts = table?.Columns.Where(c => c.Kind == ColumnKind.Text && c.Values.Count == 0).ToList() ?? [];
        var columns = texts.Select(c => c.Name).ToList();
        // "pegawai di Keuangan" may as well name the bagian.
        if (table is not null)
            columns.AddRange(schema.Tables.Where(t => t != table && schema.Keys(table.Name, t.Name).Count > 0).Select(LabelColumn).OfType<ColumnRef>().Select(c => $"{c.Table}.{c.Column}"));
        var likely = texts.Find(c => entities.HasWord(c, "kota"))?.Name ?? (table is null ? null : LabelColumn(table)?.Column) ?? columns.LastOrDefault();
        var example = likely is null ? "" : $" {likely.Replace('_', ' ')} '{l.Text}'";
        return new(DiagnosticCode.MissingValue,
            $"Kolom mana yang berisi '{l.Text}'?" + (columns.Count == 0 ? "" : $" Pilihannya: {string.Join(", ", columns)}. Contoh: yang{example}"),
            $"Which column holds '{l.Text}'?" + (columns.Count == 0 ? "" : $" The choices are: {string.Join(", ", columns)}. Example: where{example}"));
    }

    private RequestException Unexpected()
    {
        if (End)
            return new(DiagnosticCode.Grammar, "Permintaan belum lengkap.", "The request is incomplete.");
        // In "who don't live in 'Jakarta'" the value is what cannot be placed, not "who".
        int blame = _pos;
        while (blame < _lexemes.Count && _lexemes[blame].Concept is Concept.Where or Concept.With or Concept.From or Concept.In or Concept.Not or Concept.Eq or Concept.Has or Concept.HasNo or Concept.Happened or Concept.Noise)
            blame++;
        if (blame > _pos && blame < _lexemes.Count && (IsValue(_lexemes[blame]) || _lexemes[blame].IsUnknown))
            _pos = blame;
        if ((Current.Number is not null || Current.Text.Equals("paling", StringComparison.OrdinalIgnoreCase)) && At(1).IsUnknown)
            _pos++; // "10 random employees", "produk paling laku"
        if (Current.Concept == Concept.Unsupported)
            return Unsupported(Current.Text);
        if (Current.IsUnknown)
            return UnknownWord(Current);
        if (Current.Quoted is not null)
            return ValueWithoutColumn(Current);
        if (IsTable(Current) && _lexemes.Take(_pos).LastOrDefault(l => l.Concept is not (Concept.Noise or Concept.All))?.Concept == Concept.With)
        {
            var (from, other) = (_draft.From, OneTable(Current).Name);
            return new(DiagnosticCode.Ambiguous, $"'{from} dengan {other}' bisa berarti dua hal. Tulis '{from} yang punya {other}' atau '{from} beserta {other}'.",
                $"'{from} with {other}' can mean two things. Write '{from} that have {other}' or '{from} and their {other}'.");
        }
        if (blame < _lexemes.Count && _lexemes[blame] is { Concept: Concept.High or Concept.Low } rank && _draft?.From is { } ranked && Amounts(ranked) is { Count: > 0 } amounts)
        {
            return new(DiagnosticCode.MissingValue, $"Kolom mana yang {rank.Text}? Pilihannya: {string.Join(", ", amounts)}.",
                $"Which column is {rank.Text}? The choices are: {string.Join(", ", amounts)}.");
        }
        return new(DiagnosticCode.Grammar,
            $"Maksud '{Current.Text}' di bagian ini tidak jelas. Coba tulis ulang dengan kalimat yang lebih sederhana.",
            $"What '{Current.Text}' means here is not clear. Try a simpler sentence.");
    }

    public static RequestException Unsupported(string word) =>
        new(DiagnosticCode.Unsupported, $"'{word}' belum didukung. Mode ini hanya membuat query SELECT.", $"'{word}' is not supported. This mode only writes SELECT queries.");
}
