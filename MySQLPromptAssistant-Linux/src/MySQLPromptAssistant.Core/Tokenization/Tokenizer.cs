using System.Globalization;
using System.Text.RegularExpressions;

namespace MySQLPromptAssistant.Core.Tokenization;

/// <summary><see cref="Quoted"/> is a 'value', a "value" or a bare date; <see cref="Identifier"/> is a `name`.</summary>
public enum TokenKind { Word, Number, Quoted, Identifier, Symbol }

/// <param name="Text">As typed, without quotes.</param>
/// <param name="Lower">Lower-case form used for matching.</param>
public sealed record Token(TokenKind Kind, string Text, string Lower, decimal Number = 0);

/// <remarks>
/// Number rules: "5.000.000" (groups of three) uses dots as thousands separators; any other dot is a decimal point.
/// A comma separates values ("1, 2, 3"), except directly before a multiplier word ("2,5 juta").
/// </remarks>
public static partial class Tokenizer
{
    [GeneratedRegex("""
        \G(?:
          (?<space>\s+)
        | '(?<quoted>(?:[^']|'')*)' | "(?<dquoted>(?:[^"]|"")*)"
        | `(?<ident>[^`]+)`
        | (?<date>\d{4}-\d{2}-\d{2}(?:[\sT]\d{2}:\d{2}(?::\d{2})?)?)(?![\w-])
        | (?:rp\.?\s*(?=\d))?(?<number>(?:(?<![\w.])-)?(?:\d{1,3}(?:\.\d{3})+(?!\d)|\d+,\d+(?=\s*(?:ribu|rb|juta|jt|miliar|milyar|triliun)\b)|\d+(?:\.\d+)?))
        | (?<word>[\p{L}_][\w$]*(?:[-./][\p{L}_][\w$]*)*)
        | (?<symbol><>|!=|>=|<=|[=<>(),.;*?!:])
        )
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static List<Token> Tokenize(string input)
    {
        var tokens = new List<Token>();
        for (int pos = 0; pos < input.Length;)
        {
            var m = Pattern().Match(input, pos);
            if (!m.Success)
            {
                throw new RequestException(DiagnosticCode.Grammar, input[pos] is '\'' or '"' or '`'
                    ? $"Tanda kutip {input[pos]} belum ditutup."
                    : $"Karakter '{input[pos]}' tidak dikenali. Tulis nilai teks di antara tanda kutip, misalnya 'Budi'.");
            }
            pos += m.Length;
            string Value(string group) => m.Groups[group].Value;

            if (m.Groups["quoted"].Success)
                tokens.Add(new(TokenKind.Quoted, Value("quoted").Replace("''", "'"), ""));
            else if (m.Groups["dquoted"].Success)
                tokens.Add(new(TokenKind.Quoted, Value("dquoted").Replace("\"\"", "\""), ""));
            else if (m.Groups["date"].Success)
                tokens.Add(new(TokenKind.Quoted, Value("date").Replace('T', ' '), ""));
            else if (m.Groups["ident"].Success)
                tokens.Add(new(TokenKind.Identifier, Value("ident"), Value("ident").ToLowerInvariant()));
            else if (m.Groups["number"].Success)
                tokens.Add(new(TokenKind.Number, Value("number"), Value("number"), ParseNumber(Value("number"))));
            else if (m.Groups["word"].Success)
                tokens.Add(new(TokenKind.Word, Value("word"), Value("word").ToLowerInvariant()));
            else if (m.Groups["symbol"].Success && Value("symbol") is not ("?" or "!" or ":"))
                tokens.Add(new(TokenKind.Symbol, Value("symbol"), Value("symbol")));
        }
        return tokens;
    }

    private static decimal ParseNumber(string text)
    {
        var plain = ThousandsDots().IsMatch(text) ? text.Replace(".", "") : text.Replace(',', '.');
        return decimal.TryParse(plain, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new RequestException(DiagnosticCode.InvalidValue, $"Angka '{text}' terlalu besar.");
    }

    [GeneratedRegex(@"^-?\d{1,3}(\.\d{3})+$")]
    private static partial Regex ThousandsDots();
}
