using System.Text.RegularExpressions;
using MySQLPromptAssistant.Core.Normalization;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.Tokenization;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.EntityRecognition;

/// <summary>A column a phrase may refer to. Lower <see cref="Rank"/> is a closer match; 0 is the exact name.</summary>
/// <param name="WithTable">The phrase names the column and its table: "gaji pegawai", "employee salary".</param>
/// <param name="TableFirst">The words are in the opposite order: "employee name" for nama_pegawai or for employees.name.</param>
/// <param name="Partial">Only a part of the name was typed: "amount" for total_amount.</param>
public sealed record ColumnMatch(TableInfo Table, ColumnInfo Column, int Rank, bool WithTable = false, bool TableFirst = false, bool Partial = false);

/// <summary>A word that stands for a value the table definition allows: "dibayar" for status = 'dibayar', "inactive" for active = 0.</summary>
public sealed record ValueMatch(TableInfo Table, ColumnInfo Column, Literal Value, bool Negated);

/// <param name="ByRoot">Found only by stripping prefixes or endings, as "memesan" for pesanan.</param>
public sealed record EntityMatch(int Length, IReadOnlyList<TableInfo> Tables, IReadOnlyList<ColumnMatch> Columns, bool ByRoot = false);

/// <summary>Finds schema names in running text: "nama pegawai" for nama_pegawai, "gajinya" for gaji, "karyawan" for pegawai.</summary>
public sealed partial class EntityMatcher
{
    private const int Synonyms = 2, Reversed = 3, RootRank = 5, PartialRank = 10;

    private sealed record Form(TableInfo Table, ColumnInfo? Column, string[] Words, int Rank, bool WithTable = false);
    private sealed record ValueForm(TableInfo Table, ColumnInfo Column, Literal Value, string[] Words);

    private readonly VocabularyData _vocabulary;
    private readonly DatabaseSchema _schema;
    private readonly List<Form> _forms = [];
    private readonly List<ValueForm> _values = [];
    private readonly int _longest;

    public EntityMatcher(DatabaseSchema schema, VocabularyData vocabulary)
    {
        _schema = schema;
        _vocabulary = vocabulary;
        foreach (var table in schema.Tables)
        {
            var tableWords = Words(table.Name);
            _forms.Add(new(table, null, tableWords, 0));
            foreach (var column in table.Columns)
            {
                var words = Words(column.Name);
                _forms.Add(new(table, column, words, 0));
                // "nama" for pegawai.nama_pegawai, "department name" for departments.department_name
                var rest = words.Where(w => !tableWords.Any(t => Canonical(t) == Canonical(w))).ToArray();
                if (rest.Length > 0 && rest.Length < words.Length)
                    _forms.Add(new(table, column, rest, 1));
                // "nama pegawai" for pegawai.nama. "active products" is not one: it says which products, not what to show of them.
                if (rest.Length == words.Length && !column.IsBoolean)
                    _forms.Add(new(table, column, [.. words, .. tableWords], 1, WithTable: true));

                foreach (var value in column.Values)
                {
                    _values.Add(new(table, column, new StringLiteral(value), Words(value)));
                    // jenis_kelamin enum('L','P'), gender enum('M','F')
                    if (vocabulary.CodeWords.TryGetValue(string.Join("/", column.Values.Order()).ToUpperInvariant(), out var codes) && codes.TryGetValue(value.ToUpperInvariant(), out var spoken))
                        _values.AddRange(spoken.Select(s => new ValueForm(table, column, new StringLiteral(value), Words(s))));
                }
                if (column.IsBoolean)
                {
                    string[] state = [.. words.Where(w => w is not ("is" or "has"))];
                    _values.Add(new(table, column, new NumberLiteral(1), state));
                    if (state.Length < words.Length)
                        _forms.Add(new(table, column, state, 1)); // "active" for is_active
                }
            }
        }
        _longest = Math.Max(_forms.Count == 0 ? 0 : _forms.Max(f => f.Words.Length), _values.Count == 0 ? 0 : _values.Max(v => v.Words.Length));
    }

    private string Canonical(string word) => _vocabulary.Canonical(word);

    // ---- tables and columns ----

    public EntityMatch? Match(IReadOnlyList<Token> tokens, int start)
    {
        var first = tokens[start];
        if (first.Kind == TokenKind.Identifier)
            return Exact(first.Text);
        if (first.Kind != TokenKind.Word)
            return null;
        if (first.Text.IndexOf('.') is > 0 and var dot)
        {
            var table = _schema.Find(first.Text[..dot]);
            var column = table?.Find(first.Text[(dot + 1)..]);
            return column is null ? null : new(1, [], [new(table!, column, 0)]);
        }

        int available = WordsAhead(tokens, start);
        for (int length = available; length > 0; length--)
        {
            var words = tokens.Skip(start).Take(length).SelectMany(t => Words(t.Lower)).ToArray();
            var hits = _forms.Select(f => (Form: f, Rank: Compare(f, words))).Where(h => h.Rank >= 0).ToList();
            if (hits.Count > 0)
                return Result(length, hits, byRoot: false);
        }

        // Last resort, and only for a single word: "memesan" → pesanan, "digaji" → gaji, "ordered" → orders, "terjual" → whatever holds the sales.
        bool sales = _vocabulary.IsPurchase(first.Lower) || _vocabulary.IsSales(first.Lower) && (start == 0 || char.IsLower(first.Text[0])); // "bagian Penjualan" is a name
        var roots = Canonicals(sales ? _vocabulary.PurchaseTables : WordForms.Roots(first.Lower, nouns: true));
        var byRoot = _forms.Where(f => f.Words.Length == 1 && roots.Overlaps(Canonicals(WordForms.Roots(f.Words[0], nouns: true))))
            .Select(f => (Form: f, Rank: f.Rank + RootRank)).ToList();
        return byRoot.Count > 0 ? Result(1, byRoot, byRoot: true) : null;
    }

    /// <summary>
    /// Adds columns of which only a part of the name was typed: "amount" for total_amount. They count for less than any full
    /// match, but a customer's full_name is a likelier "name" than that of a category nobody mentioned.
    /// </summary>
    /// <param name="alone">Also accept the part without the name of its table.</param>
    public EntityMatch? WithPartial(IReadOnlyList<Token> tokens, int start, EntityMatch? match, bool alone)
    {
        if (tokens[start].Kind != TokenKind.Word || tokens[start].Text.Contains('.') || match is { ByRoot: true })
            return match;
        // "customer name", "order amount", "nama pelanggan"
        for (int length = WordsAhead(tokens, start); length > Math.Max(1, match?.Length ?? 0); length--)
        {
            var words = tokens.Skip(start).Take(length).SelectMany(t => Words(t.Lower)).ToArray();
            var named = _forms.Where(f => f is { Column.IsBoolean: false, WithTable: false } && !_schema.IsKey(f.Table.Name, f.Column))
                .Select(f => (Form: f, Named: PartWithTable(f, words))).Where(f => f.Named is not null)
                // "orders shipped" says what happened to them, "order date" is a column
                .Where(f => !(f.Named!.Value && NamesDate(tokens[start + length - 1].Lower, f.Form.Column!)))
                .Select(f => new ColumnMatch(f.Form.Table, f.Form.Column!, PartialRank, WithTable: true, TableFirst: f.Named!.Value, Partial: true)).Distinct().ToList();
            if (named.Count > 0)
                return new(length, [], named);
        }
        if (!alone)
            return match;
        for (int length = match?.Length ?? WordsAhead(tokens, start); length > 0; length--)
        {
            var words = tokens.Skip(start).Take(length).SelectMany(t => Words(t.Lower)).ToArray();
            var parts = _forms.Where(f => f is { Column: { IsBoolean: false } column, WithTable: false } && !_schema.IsKey(f.Table.Name, column) && IsPart(words, f.Words))
                .Select(f => (f.Table, Column: f.Column!)).Distinct()
                .Where(p => match?.Columns.Any(c => c.Table == p.Table) != true)
                .Select(p => new ColumnMatch(p.Table, p.Column, PartialRank, Partial: true)).ToList();
            if (parts.Count > 0)
                return match is null ? new(length, [], parts) : match.Columns.Count == 0 ? match : match with { Columns = [.. match.Columns, .. parts] };
            if (match is not null)
                return match;
        }
        return match;
    }

    private bool IsPart(string[] words, string[] name) =>
        words.Length < name.Length && Enumerable.Range(0, name.Length - words.Length + 1).Any(i => SameWords(name[i..(i + words.Length)], words, Canonical));

    /// <summary>True for "customer name", false for "nama pelanggan", null when the words are not a table and a part of its column.</summary>
    private bool? PartWithTable(Form form, string[] words)
    {
        var table = Words(form.Table.Name);
        if (words.Length <= table.Length)
            return null;
        return SameWords(table, words[..table.Length], Canonical) && IsPart(words[table.Length..], form.Words) ? true
            : SameWords(table, words[^table.Length..], Canonical) && IsPart(words[..^table.Length], form.Words) ? false : null;
    }

    private static EntityMatch Result(int length, List<(Form Form, int Rank)> hits, bool byRoot)
    {
        var tables = hits.Where(h => h.Form.Column is null).ToList();
        int best = tables.Count == 0 ? 0 : tables.Min(t => t.Rank);
        return new(length,
            [.. tables.Where(t => t.Rank == best).Select(t => t.Form.Table)],
            [.. hits.Where(h => h.Form.Column is not null)
                .GroupBy(h => (h.Form.Table, h.Form.Column))
                .Select(g => g.MinBy(h => h.Rank))
                .Select(h => new ColumnMatch(h.Form.Table, h.Form.Column!, h.Rank, h.Form.WithTable, TableFirst: h.Rank - h.Form.Rank == Reversed))], byRoot);
    }

    private EntityMatch? Exact(string name)
    {
        var table = _schema.Find(name);
        var columns = _schema.Tables.Select(t => (Table: t, Column: t.Find(name))).Where(c => c.Column is not null)
            .Select(c => new ColumnMatch(c.Table, c.Column!, 0)).ToList();
        return table is null && columns.Count == 0 ? null : new(1, table is null ? [] : [table], columns);
    }

    /// <summary>-1 for no match, otherwise the rank, which grows when synonyms were needed or the order is reversed (employee_name).</summary>
    private int Compare(Form form, string[] typed)
    {
        if (form.Words.Length != typed.Length)
            return -1;
        if (typed.Length > 1 && typed.Any(_vocabulary.IsVerb))
            return SameWords(form.Words, typed, w => w) ? form.Rank : -1;
        if (SameWords(form.Words, typed, w => w))
            return form.Rank;
        if (SameWords(form.Words, typed, Canonical))
            return form.Rank + Synonyms;
        return typed.Length > 1 && SameWords(form.Words, [.. typed.Reverse()], Canonical) ? form.Rank + Reversed : -1;
    }

    private static bool SameWords(string[] form, string[] typed, Func<string, string> key)
    {
        for (int i = 0; i < form.Length; i++)
        {
            var expected = key(form[i]);
            if (!WordForms.Light(typed[i]).Any(v => key(v) == expected))
                return false;
        }
        return true;
    }

    // ---- values from the table definition ----

    /// <param name="inflected">Also accept verb forms, such as "dibatalkan" for 'batal'. Not wanted for the first word, which may be a command.</param>
    public (int Length, IReadOnlyList<ValueMatch> Values)? MatchValue(IReadOnlyList<Token> tokens, int start, bool inflected)
    {
        if (tokens[start].Kind != TokenKind.Word)
            return null;
        for (int length = WordsAhead(tokens, start); length > 0; length--)
        {
            var words = tokens.Skip(start).Take(length).SelectMany(t => Words(t.Lower)).ToArray();
            var hits = _values.Where(v => v.Value is StringLiteral && v.Words.Length == words.Length && SameWords(v.Words, words, VocabularyData.Stem))
                .Select(v => new ValueMatch(v.Table, v.Column, v.Value, false)).ToList();
            if (hits.Count > 0)
                return (length, hits);
        }

        var single = _values.Where(v => v.Words.Length == 1).ToList();
        foreach (var word in WordForms.Light(tokens[start].Lower))
        {
            foreach (var prefix in new[] { "non-", "non", "un", "in", "tak" })
            {
                if (word.StartsWith(prefix) && single.Where(v => v.Words[0] == word[prefix.Length..]).ToList() is { Count: > 0 } negated)
                    return (1, [.. negated.Select(v => new ValueMatch(v.Table, v.Column, v.Value, true))]);
            }
        }
        if (!inflected)
            return null;
        var roots = WordForms.Roots(tokens[start].Lower, nouns: false);
        var byRoot = single.Where(v => v.Value is StringLiteral && roots.Overlaps(WordForms.Roots(v.Words[0], nouns: false))).ToList();
        return byRoot.Count > 0 ? (1, [.. byRoot.Select(v => new ValueMatch(v.Table, v.Column, v.Value, false))]) : null;
    }

    // ---- single words ----

    /// <summary>"lahir" in "yang lahir tahun 2000" belongs to tanggal_lahir.</summary>
    public bool NamesDate(string word, ColumnInfo column) =>
        column.Kind == ColumnKind.Temporal && column.BaseType != "time"
        && Words(column.Name).Any(w => w.Length >= 4 && Canonical(w) != "tanggal" && WordForms.Roots(w, nouns: false).Overlaps(WordForms.Roots(word, nouns: false)));

    /// <summary>order_date and ordered_at are the dates of the table orders itself; shipped_date is another moment.</summary>
    public bool NamesOwnDate(TableInfo table, ColumnInfo column) =>
        Words(table.Name).SelectMany(w => WordForms.Roots(VocabularyData.Stem(w), nouns: true)).Any(root => NamesDate(root, column));

    /// <summary>"nama guru" for nama_guru: whoever says that names the table guru as well.</summary>
    public bool NamesTable(TableInfo table, ColumnInfo column) => Words(table.Name).All(t => Words(column.Name).Any(c => Canonical(c) == Canonical(t)));

    public bool NamesDate(string word) => _schema.Tables.Any(t => t.Columns.Any(c => NamesDate(word, c)));

    public bool HasWord(ColumnInfo column, params ReadOnlySpan<string> canonical)
    {
        foreach (var word in Words(column.Name))
        {
            if (canonical.Contains(Canonical(word)))
                return true;
        }
        return false;
    }

    public bool IsScore(string word) => WordForms.Light(word.ToLowerInvariant()).Any(w => Canonical(w) == "nilai");

    public bool IsPhone(string word) => WordForms.Light(word).Any(w => Canonical(w) == "telepon");

    /// <summary>All words of the schema, with the synonyms people may type instead.</summary>
    public IEnumerable<string> SchemaWords() =>
        _forms.SelectMany(f => f.Words).Concat(_values.SelectMany(v => v.Words)).Distinct()
            .SelectMany(w => _vocabulary.SynonymsOf(Canonical(w)).Prepend(w)).Distinct();

    /// <summary>The closest table or column name, for "did you mean" hints.</summary>
    public string? Suggest(string word)
    {
        var lower = word.ToLowerInvariant();
        var best = _schema.Tables.SelectMany(t => t.Columns.Select(c => c.Name).Prepend(t.Name)).Distinct()
            .Select(n => (Name: n, Distance: n.ToLowerInvariant().Split('_').Append(n.ToLowerInvariant()).Min(p => Spelling.Distance(p, lower))))
            .OrderBy(n => n.Distance).FirstOrDefault();
        return best.Name is not null && best.Distance <= Math.Max(1, word.Length / 3) ? best.Name : null;
    }

    private HashSet<string> Canonicals(IEnumerable<string> words) => [.. words.Select(Canonical)];

    private int WordsAhead(IReadOnlyList<Token> tokens, int start)
    {
        int count = 0;
        while (count < _longest && start + count < tokens.Count && tokens[start + count] is { Kind: TokenKind.Word } t && !t.Text.Contains('.'))
            count++;
        return count;
    }

    private static string[] Words(string name) =>
        CamelCase().Replace(name, "$1_$2").ToLowerInvariant().Split(['_', ' '], StringSplitOptions.RemoveEmptyEntries);

    [GeneratedRegex("(\\p{Ll})(\\p{Lu})")]
    private static partial Regex CamelCase();
}
