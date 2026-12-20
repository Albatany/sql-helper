using System.Text.RegularExpressions;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.Tokenization;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.EntityRecognition;

/// <summary>A column a phrase may refer to. Lower <see cref="Rank"/> is a closer match; 0 is the exact name.</summary>
public sealed record ColumnMatch(TableInfo Table, ColumnInfo Column, int Rank);
public sealed record EntityMatch(int Length, IReadOnlyList<TableInfo> Tables, IReadOnlyList<ColumnMatch> Columns);

/// <summary>Finds schema names in running text: "nama pegawai" for nama_pegawai, "gajinya" for gaji, "karyawan" for pegawai.</summary>
public sealed partial class EntityMatcher
{
    private sealed record Form(TableInfo Table, ColumnInfo? Column, string[] Words, int Rank);

    private readonly VocabularyData _vocabulary;
    private readonly DatabaseSchema _schema;
    private readonly List<Form> _forms = [];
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
                // "nama" for pegawai.nama_pegawai
                var rest = words.Except(tableWords).ToArray();
                if (rest.Length > 0 && rest.Length < words.Length)
                    _forms.Add(new(table, column, rest, 1));
                // "nama pegawai" for pegawai.nama
                if (rest.Length == words.Length)
                    _forms.Add(new(table, column, [.. words, .. tableWords], 1));
            }
        }
        _longest = _forms.Count == 0 ? 0 : _forms.Max(f => f.Words.Length);
    }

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

        int available = tokens.Skip(start).TakeWhile(t => t.Kind == TokenKind.Word && !t.Text.Contains('.')).Take(_longest).Count();
        for (int length = available; length > 0; length--)
        {
            var words = tokens.Skip(start).Take(length).SelectMany(t => Words(t.Lower)).ToArray();
            var hits = _forms.Select(f => (Form: f, Rank: Compare(f, words))).Where(h => h.Rank >= 0).ToList();
            if (hits.Count == 0)
                continue;
            var tables = hits.Where(h => h.Form.Column is null).ToList();
            int best = tables.Count == 0 ? 0 : tables.Min(t => t.Rank);
            return new(length,
                [.. tables.Where(t => t.Rank == best).Select(t => t.Form.Table)],
                [.. hits.Where(h => h.Form.Column is not null)
                    .GroupBy(h => (h.Form.Table, h.Form.Column))
                    .Select(g => new ColumnMatch(g.Key.Table, g.Key.Column!, g.Min(h => h.Rank)))]);
        }
        return null;
    }

    /// <summary>The closest table or column name, for "did you mean" hints.</summary>
    public string? Suggest(string word)
    {
        var lower = word.ToLowerInvariant();
        var best = _schema.Tables.SelectMany(t => t.Columns.Select(c => c.Name).Prepend(t.Name)).Distinct()
            .Select(n => (Name: n, Distance: n.ToLowerInvariant().Split('_').Append(n.ToLowerInvariant()).Min(p => Distance(p, lower))))
            .OrderBy(n => n.Distance).FirstOrDefault();
        return best.Name is not null && best.Distance <= Math.Max(1, word.Length / 3) ? best.Name : null;
    }

    private EntityMatch? Exact(string name)
    {
        var table = _schema.Find(name);
        var columns = _schema.Tables.Select(t => (Table: t, Column: t.Find(name))).Where(c => c.Column is not null)
            .Select(c => new ColumnMatch(c.Table, c.Column!, 0)).ToList();
        return table is null && columns.Count == 0 ? null : new(1, table is null ? [] : [table], columns);
    }

    /// <summary>-1 for no match, otherwise the rank: +2 when synonyms were needed, +1 when the order is reversed (employee_name).</summary>
    private int Compare(Form form, string[] typed)
    {
        if (form.Words.Length != typed.Length)
            return -1;
        // "ber-" belongs to the start of a phrase: "pegawai bernama 'X'" is not the column "nama pegawai".
        if (SameWords(form.Words, typed, w => w, prefix: true))
            return form.Rank;
        if (SameWords(form.Words, typed, _vocabulary.Canonical, prefix: true))
            return form.Rank + 2;
        return typed.Length > 1 && SameWords(form.Words, [.. typed.Reverse()], _vocabulary.Canonical, prefix: false) ? form.Rank + 3 : -1;
    }

    private static bool SameWords(string[] form, string[] typed, Func<string, string> key, bool prefix)
    {
        for (int i = 0; i < form.Length; i++)
        {
            var expected = key(form[i]);
            if (!Variants(typed[i], prefix && i == 0).Any(v => key(v) == expected))
                return false;
        }
        return true;
    }

    /// <summary>"gajinya" → gaji, "bergaji" → gaji, "pegawai-pegawai" → pegawai.</summary>
    private static IEnumerable<string> Variants(string word, bool prefix)
    {
        yield return word;
        if (word.Length > 5 && word.EndsWith("nya"))
            yield return word[..^3];
        if (prefix && word.Length > 5 && word.StartsWith("ber"))
            yield return word[3..];
        int half = word.Length / 2;
        if (word.Length > 4 && word[half] == '-' && word[..half] == word[(half + 1)..])
            yield return word[..half];
    }

    private static string[] Words(string name) =>
        CamelCase().Replace(name, "$1_$2").ToLowerInvariant().Split(['_', ' '], StringSplitOptions.RemoveEmptyEntries);

    [GeneratedRegex("(\\p{Ll})(\\p{Lu})")]
    private static partial Regex CamelCase();

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int diagonal = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
                (diagonal, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[^1];
    }
}
