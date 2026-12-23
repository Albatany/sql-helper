using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MySQLPromptAssistant.Core.Tokenization;

internal enum SqlTokenKind { Word, Name, Text, Number, Symbol, End }

/// <param name="Value">A word, number or symbol as written; a name or text without its quotes and escapes.</param>
/// <param name="DoubleQuoted">"x" is a text in MySQL, but a name in most other databases.</param>
internal sealed record SqlToken(SqlTokenKind Kind, string Value, bool DoubleQuoted = false);

/// <summary>Splits SQL as MySQL does, with its comments, quotes and escapes. Comments are left out.</summary>
internal static partial class SqlLexer
{
    // Longer symbols first. What is missing here is refused: ':=' and '@' (variables), '||' (OR or CONCAT, depending on the server), '\' (client commands).
    private static readonly string[] Symbols = ["<=>", "->>", "->", "<=", ">=", "<>", "!=", "&&", "=", "<", ">", "+", "-", "*", "/", "%", "(", ")", ",", ".", ";"];

    [GeneratedRegex(@"\G(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?(?![\w$])", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    [GeneratedRegex(@"\G[\p{L}_$][\p{L}\p{Nd}_$]*", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    public static List<SqlToken> Read(string sql)
    {
        // A control character is a key press for the client, and a format character can hide what a line really says.
        if (sql.EnumerateRunes().Any(r => r.Value is not ('\t' or '\n' or '\r') && IsUnsafe(r)))
            throw Refused("SQL itu berisi karakter tersembunyi atau karakter kontrol.", "The SQL contains hidden or control characters.");

        var tokens = new List<SqlToken>();
        int i = 0;
        char Ahead(int n) => i + n < sql.Length ? sql[i + n] : '\n';
        while (i < sql.Length)
        {
            char c = sql[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '#' || c == '-' && Ahead(1) == '-' && char.IsWhiteSpace(Ahead(2)))
            {
                int end = sql.IndexOf('\n', i);
                i = end < 0 ? sql.Length : end;
            }
            else if (c == '/' && Ahead(1) == '*')
            {
                int end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                // The server runs what is inside /*! ... */, and MariaDB inside /*M! ... */.
                if (end < 0 || Ahead(2) == '!' || Ahead(2) == 'M' && Ahead(3) == '!')
                    throw Refused("Komentar seperti itu tidak diizinkan di dalam SQL.", "That kind of comment is not allowed in the SQL.");
                i = end + 2;
            }
            else if (c is '\'' or '"' or '`')
            {
                tokens.Add(Quoted(sql, ref i));
            }
            // In "t.5" the dot belongs to a name.
            else if (Number().Match(sql, i) is { Success: true } number && !(c == '.' && tokens.Count > 0 && tokens[^1].Kind is SqlTokenKind.Word or SqlTokenKind.Name))
            {
                tokens.Add(new(SqlTokenKind.Number, number.Value));
                i += number.Length;
            }
            else if (Word().Match(sql, i) is { Success: true } word)
            {
                tokens.Add(new(SqlTokenKind.Word, word.Value));
                i += word.Length;
            }
            else
            {
                var symbol = Symbols.FirstOrDefault(s => string.CompareOrdinal(sql, i, s, 0, s.Length) == 0)
                    ?? throw Refused($"Tanda '{sql.AsSpan(i, Math.Min(2, sql.Length - i))}' tidak diizinkan di dalam SQL.", $"'{sql.AsSpan(i, Math.Min(2, sql.Length - i))}' is not allowed in the SQL. "
                        + "Use CONCAT for joining text, OR for conditions, and no variables.");
                tokens.Add(new(SqlTokenKind.Symbol, symbol));
                i += symbol.Length;
            }
        }
        tokens.Add(new(SqlTokenKind.End, ""));
        return tokens;
    }

    private static SqlToken Quoted(string sql, ref int i)
    {
        char quote = sql[i++];
        var value = new StringBuilder();
        for (; i < sql.Length; i++)
        {
            char c = sql[i];
            if (c == quote)
            {
                i++;
                if (i == sql.Length || sql[i] != quote)
                {
                    if (value.ToString().EnumerateRunes().Any(IsUnsafe))
                        throw Refused("Teks dengan baris baru atau karakter kontrol tidak bisa diketikkan ke klien.", "A text with a line break or a control character cannot be typed into the client.");
                    return new(quote == '`' ? SqlTokenKind.Name : SqlTokenKind.Text, value.ToString(), quote == '"');
                }
            }
            else if (c == '\\' && quote != '`' && i + 1 < sql.Length)
            {
                c = sql[++i];
                if (c is '%' or '_')
                    value.Append('\\'); // only LIKE gives \% and \_ a meaning, so the backslash stays
                c = c switch { 'n' => '\n', 'r' => '\r', 't' => '\t', 'b' => '\b', '0' => '\0', 'Z' => '\x1a', _ => c };
            }
            value.Append(c);
        }
        throw Refused("Ada tanda kutip yang tidak ditutup di dalam SQL.", "A quote in the SQL is not closed.");
    }

    private static bool IsUnsafe(Rune rune) => rune == Rune.ReplacementChar || Rune.GetUnicodeCategory(rune)
        is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse;

    private static RequestException Refused(string id, string en) => new(DiagnosticCode.UnsafeSql, id, en);
}
