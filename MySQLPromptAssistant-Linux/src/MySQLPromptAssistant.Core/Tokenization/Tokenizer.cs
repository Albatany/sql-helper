using System.Globalization;
using System.Text.RegularExpressions;

namespace MySQLPromptAssistant.Core.Tokenization;

/// <summary><see cref="Quoted"/> is a 'value', a "value" or a bare date; <see cref="Identifier"/> is a `name`.</summary>
public enum TokenKind { Word, Number, Quoted, Identifier, Symbol }

/// <param name="Text">As typed, without quotes.</param>
/// <param name="Lower">Lower-case form used for matching.</param>
public sealed record Token(TokenKind Kind, string Text, string Lower, decimal Number = 0)
{
    /// <summary>What the user wrote, if <see cref="Text"/> is the full form of a short or informal word.</summary>
    public string? Typed { get; init; }
}

/// <remarks>
/// Number rules: groups of three digits are thousands ("5.000.000", "5,000,000"); any other dot is a decimal point.
/// "3,5" is read as 3.5, and split again where a list or a whole number is expected.
/// </remarks>
public static partial class Tokenizer
{
    [GeneratedRegex("""
        \G(?:
          (?<space>\s+)
        | '(?<quoted>(?:[^']|'')*)' | "(?<dquoted>(?:[^"]|"")*)"
        | `(?<ident>[^`]+)`
        | (?<date>\d{4}-\d{2}-\d{2}(?:[\sT]\d{2}:\d{2}(?::\d{2})?)?)(?![\w-])
        | (?<slashed>\d{1,2}[/-]\d{1,2}[/-]\d{4})(?![\w-])
        | (?:(?:rp\.?|idr|usd|[$€£])\s*(?=\d))?(?<number>(?:(?<![\w.])-)?(?:
              \d{1,3}(?:\.\d{3})+(?!\d)
            | \d{1,3}(?:,\d{3})+(?!\d)
            | \d+,\d+(?=\s*(?:ribu|rb|juta|jt|miliar|milyar|triliun)\b)
            | \d+,\d{1,2}(?![\d,])
            | \d+(?:\.\d+)?))(?:(?:st|nd|rd|th)\b)?
        | (?<word>[\p{L}_][\w$]*(?:[-./][\p{L}_][\w$]*)*(?:'(?:s|t|re|ve|ll|d|m)\b|'(?=\s|$))?)
        | (?<symbol><>|!=|>=|<=|[≥≤≠&=<>(),.;*?!:])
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
                throw input[pos] is '\'' or '"' or '`'
                    ? new RequestException(DiagnosticCode.Grammar, $"Tanda kutip {input[pos]} belum ditutup.", $"The quote {input[pos]} is not closed.")
                    : new RequestException(DiagnosticCode.Grammar,
                        $"Karakter '{input[pos]}' tidak dikenali. Tulis nilai teks di antara tanda kutip, misalnya 'Budi'.",
                        $"The character '{input[pos]}' is not recognised. Put text values between quotes, for example 'Ana'.");
            }
            pos += m.Length;
            string Value(string group) => m.Groups[group].Value;

            if (m.Groups["quoted"].Success)
                tokens.Add(new(TokenKind.Quoted, Value("quoted").Replace("''", "'"), ""));
            else if (m.Groups["dquoted"].Success)
                tokens.Add(new(TokenKind.Quoted, Value("dquoted").Replace("\"\"", "\""), ""));
            else if (m.Groups["date"].Success)
                tokens.Add(new(TokenKind.Quoted, Value("date").Replace('T', ' '), ""));
            else if (m.Groups["slashed"].Success)
                tokens.Add(new(TokenKind.Quoted, Slashed(Value("slashed")), ""));
            else if (m.Groups["ident"].Success)
                tokens.Add(new(TokenKind.Identifier, Value("ident"), Value("ident").ToLowerInvariant()));
            else if (m.Groups["number"].Success)
                tokens.Add(new(TokenKind.Number, Value("number"), Value("number"), ParseNumber(Value("number"))));
            else if (m.Groups["word"].Success)
                tokens.Add(new(TokenKind.Word, Value("word"), Value("word").ToLowerInvariant()));
            else if (m.Groups["symbol"].Success && Value("symbol") is not ("?" or "!" or ":"))
            {
                var symbol = Value("symbol") switch { "≥" => ">=", "≤" => "<=", "≠" => "!=", var s => s };
                tokens.Add(symbol == "&" ? new(TokenKind.Word, "&", "&") : new(TokenKind.Symbol, symbol, symbol));
            }
        }
        return tokens;
    }

    public static decimal ParseNumber(string text)
    {
        var plain = ThousandsDots().IsMatch(text) ? text.Replace(".", "") : ThousandsCommas().IsMatch(text) ? text.Replace(",", "") : text.Replace(',', '.');
        return decimal.TryParse(plain, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new RequestException(DiagnosticCode.InvalidValue, $"Angka '{text}' terlalu besar.", $"The number '{text}' is too large.");
    }

    /// <summary>31/01/2024 has one meaning; 02/03/2024 is March in Indonesia and February in the United States.</summary>
    private static string Slashed(string text)
    {
        var p = text.Split('/', '-').Select(int.Parse).ToArray();
        var (day, month) = p[1] > 12 ? (p[1], p[0]) : (p[0], p[1]);
        if (p[0] <= 12 && p[1] <= 12 && p[0] != p[1])
        {
            throw new RequestException(DiagnosticCode.Ambiguous,
                $"Tanggal {text} bisa dibaca dua cara. Tulis sebagai tahun-bulan-tanggal, misalnya {p[2]}-{p[1]:00}-{p[0]:00}.",
                $"The date {text} can be read in two ways. Write it as year-month-day, for example {p[2]}-{p[1]:00}-{p[0]:00}.");
        }
        return $"{p[2]:0000}-{month:00}-{day:00}";
    }

    [GeneratedRegex(@"^-?\d{1,3}(\.\d{3})+$")]
    private static partial Regex ThousandsDots();

    [GeneratedRegex(@"^-?\d{1,3}(,\d{3})+$")]
    private static partial Regex ThousandsCommas();
}
