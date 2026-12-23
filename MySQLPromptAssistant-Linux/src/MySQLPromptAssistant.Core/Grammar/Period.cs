using MySQLPromptAssistant.Core.Tokenization;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.Grammar;

/// <summary>A stretch of days: from <see cref="Start"/> up to, but not including, <see cref="End"/>.</summary>
/// <param name="Open">"7 hari terakhir" has no end.</param>
/// <param name="AssumedYear">The month was given without a year.</param>
internal sealed record Period(DateOnly Start, DateOnly End, bool Open = false, bool AssumedYear = false)
{
    public static Period Day(DateOnly day) => new(day, day.AddDays(1));
    public static Period Year(int year) => new(new(year, 1, 1), new(year + 1, 1, 1));
    public static Period Month(int year, int month) => new(new(year, month, 1), new DateOnly(year, month, 1).AddMonths(1));

    public bool IsDay => !Open && End == Start.AddDays(1);
}

/// <summary>Reads "hari ini", "3 bulan terakhir", "Juli 2020", "January 1, 2020" and the like.</summary>
internal sealed class PeriodReader(VocabularyData vocabulary, DateOnly today)
{
    public (Period Period, int Length)? Read(IReadOnlyList<Token> tokens, int start)
    {
        Token? At(int offset) => start + offset < tokens.Count ? tokens[start + offset] : null;
        string? Word(int offset) => At(offset) is { Kind: TokenKind.Word } t ? t.Lower.EndsWith("'s") ? t.Lower[..^2] : t.Lower : null;
        int? Month(int offset) => Word(offset) is { } w && vocabulary.Months.TryGetValue(w, out var m) ? m : null;
        TimeUnit? Unit(int offset) => Word(offset) is { } w && vocabulary.TimeUnits.TryGetValue(w, out var u) ? u : null;
        int? Count(int offset) =>
            At(offset) is { Kind: TokenKind.Number, Number: > 0 and < 10000 } n && n.Number == decimal.Truncate(n.Number) ? (int)n.Number
            : Word(offset) is { } w && vocabulary.NumberWords.TryGetValue(w, out var v) && v > 0 ? (int)v : null;
        int? Year(int offset) => Count(offset) is >= 1000 and var y && At(offset)!.Text.Length == 4 ? y : null;
        // The number of words matched, longest phrase first; 0 for none.
        int Phrase(int offset, PeriodWord kind) => vocabulary.PeriodWords[kind].Select(p => p.Split(' '))
            .Where(p => p.Select((w, i) => Word(offset + i) == w).All(same => same)).Select(p => p.Length).DefaultIfEmpty(0).Max();

        foreach (var (kind, days) in new[] { (PeriodWord.Today, 0), (PeriodWord.Yesterday, -1), (PeriodWord.Tomorrow, 1) })
        {
            if (Phrase(0, kind) is > 0 and var length)
                return (Period.Day(today.AddDays(days)), length);
        }

        // "1 Januari 2020", "1st of January 2020", "January 1, 2020"
        int of = Word(1) == "of" ? 1 : 0;
        if (Count(0) is { } day && Month(1 + of) is { } month && Day(Year(2 + of), month, day) is { } date)
            return (date, 2 + of + (Year(2 + of) is null ? 0 : 1));
        if (Month(0) is { } first && Count(1) is <= 31 and { } dayAfter)
        {
            int comma = At(2)?.Symbol(",") == true ? 1 : 0;
            if (Year(2 + comma) is { } year && Day(year, first, dayAfter) is { } full)
                return (full, 3 + comma);
        }

        // "Juli 2020", "bulan Juli"; "may" and "march" alone are ordinary English words unless capitalised
        int named = Unit(0) == TimeUnit.Month && Month(1) is not null ? 1 : 0;
        if (Month(named) is { } m)
        {
            if (Year(named + 1) is { } year)
                return (Period.Month(year, m), named + 2);
            if (named == 1 || Word(0) is not ("may" or "march") || char.IsUpper(At(0)!.Text[0]))
                return (Period.Month(today.Year, m) with { AssumedYear = true }, named + 1);
        }
        if (Unit(0) == TimeUnit.Year && Year(1) is { } only)
            return (Period.Year(only), 2);

        // "bulan ini", "last month"
        foreach (var (kind, step) in new[] { (PeriodWord.This, 0), (PeriodWord.Previous, -1), (PeriodWord.Next, 1) })
        {
            // "bulan ini", but not the "month this" of "per month this year"
            if (Unit(0) is { } unit and not TimeUnit.Day && vocabulary.LanguageOf(Word(0)!) != Language.English && Phrase(1, kind) is > 0 and var after)
                return (Around(unit, step), 1 + after);
            if (Phrase(0, kind) is > 0 and var before && Unit(before) is { } next and not TimeUnit.Day)
                return (Around(next, step), before + 1);
        }

        // "7 hari terakhir", "last 7 days", "3 days ago"
        if (Count(0) is { } n && Unit(1) is { } counted)
        {
            if (Phrase(2, PeriodWord.Recent) is > 0 and var recent)
                return (Since(n, counted), 2 + recent);
            if (Phrase(2, PeriodWord.Ago) is > 0 and var ago)
                return (Period.Day(Back(n, counted)), 2 + ago);
        }
        if (Phrase(0, PeriodWord.Recent) is > 0 and var lead && Count(lead) is { } many && Unit(lead + 1) is { } units)
            return (Since(many, units), lead + 2);
        return null;
    }

    private Period? Day(int? year, int month, int day)
    {
        int y = year ?? today.Year;
        return day >= 1 && day <= DateTime.DaysInMonth(y, month) ? Period.Day(new(y, month, day)) with { AssumedYear = year is null } : null;
    }

    private Period Around(TimeUnit unit, int step)
    {
        if (unit == TimeUnit.Year)
            return Period.Year(today.Year + step);
        if (unit == TimeUnit.Month)
        {
            var month = today.AddMonths(step);
            return Period.Month(month.Year, month.Month);
        }
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7) + 7 * step);
        return new(monday, monday.AddDays(7));
    }

    private Period Since(int count, TimeUnit unit) => new(Back(count, unit), DateOnly.MaxValue, Open: true);

    private DateOnly Back(int count, TimeUnit unit) => unit switch
    {
        TimeUnit.Day => today.AddDays(-count),
        TimeUnit.Week => today.AddDays(-7 * count),
        TimeUnit.Month => today.AddMonths(-count),
        _ => today.AddYears(-Math.Min(count, today.Year - 1)),
    };
}

internal static class TokenExtensions
{
    public static bool Symbol(this Token token, string symbol) => token.Kind == TokenKind.Symbol && token.Text == symbol;
}
