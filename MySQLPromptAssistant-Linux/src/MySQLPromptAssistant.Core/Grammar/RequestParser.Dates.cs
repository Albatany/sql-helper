using System.Globalization;
using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.Grammar;

/// <summary>Conditions on dates: "pegawai yang masuk tahun 2020", "orders from last month", "between March and May 2025".</summary>
internal sealed partial class RequestParser
{
    /// <summary>The period at the current position.</summary>
    /// <param name="loose">The context is about time, so a bare 2020 is a year.</param>
    private Period? PeriodAt(bool loose) => Current.Period ?? (loose && IsYear(Current) ? Period.Year((int)Current.Number!.Value) : null);

    private static bool IsYear(Lexeme l) => l is { Number: >= 1900 and <= 2100, Multiplier: 1, Text.Length: 4 };

    /// <param name="of">The table whose date is meant, when it is not the one listed.</param>
    /// <param name="loose">A period came right before, so a bare 2020 is a year as well.</param>
    private Head? PeriodHead(bool negated, string? of = null, bool loose = false)
    {
        int start = _pos;
        // "orders ordered yesterday": the verb repeats the table
        string? verb = Is(Concept.Happened) || Current.Verb && Current.Tables.Any(t => t.Name == (of ?? _draft.From)) || Current.Values.Count > 0 && Moment(Current, of ?? _draft.From) is not null ? Current.Text : null;
        if (verb is not null)
            _pos++;
        else if (_pos > 0 && _lexemes[_pos - 1].Values.Count > 0)
            verb = _lexemes[_pos - 1].Text; // "orders shipped yesterday", when there is a shipped_date
        bool acts = verb is not null && _pos > start;
        Skip();
        bool located = Accept(Concept.From, Concept.In);
        Skip();
        Op? op = Current.Concept switch
        {
            Concept.Gt => Op.Greater,
            Concept.Lt => Op.Less,
            Concept.Ge => Op.GreaterOrEqual,
            Concept.Le or Concept.Until => Op.LessOrEqual,
            Concept.Between => Op.Between,
            _ => null,
        };
        bool temporal = op is not null && vocabulary.AllowsTime(Current.Text);
        if (op is not null)
            _pos++;
        Skip(Concept.From);
        if (PeriodAt(loose: loose || acts || located || temporal) is { } first && (op is null || temporal || Current.Period is not null))
        {
            var text = Current.Text;
            int known = Notes.Count;
            var column = DateColumn(verb, of) ?? throw NoDate(text);
            var chosen = Notes[known..];
            Notes.RemoveRange(known, chosen.Count);
            _pos++;
            return new(() =>
            {
                Notes.AddRange(chosen);
                return ReadPeriod(column, op ?? Op.Equal, negated, first);
            });
        }
        _pos = start;
        return null;
    }

    /// <summary>Reads the end of the range, if there is one, after its first period.</summary>
    private Condition ReadPeriod(ColumnRef column, Op op, bool negated, Period first)
    {
        _lastOperand = column;
        Period? last = null;
        if (op is Op.Between or Op.Range || Is(Concept.Until))
        {
            if (!Accept(Concept.And, Concept.Until))
                throw new RequestException(DiagnosticCode.MissingValue, "Rentang tanggal belum lengkap. Contoh: antara Januari dan Maret 2024", "The date range is incomplete. For example: between January and March 2024");
            Skip(Concept.From, Concept.In);
            last = PeriodAt(loose: true) ?? throw new RequestException(DiagnosticCode.InvalidValue, $"Akhir rentang tanggal tidak jelas pada '{Current.Text}'.", $"The end of the date range is not clear at '{Current.Text}'.");
            _pos++;
            // "between March and May 2025": the year belongs to both.
            if (first.AssumedYear && !last.AssumedYear)
            {
                int years = last.Start.Year - first.Start.Year;
                first = new(first.Start.AddYears(years), first.End.AddYears(years));
            }
            if (first.Start > last.Start)
                throw new RequestException(DiagnosticCode.InvalidValue, "Rentang tanggal terbalik: awalnya sesudah akhirnya.", "The date range is reversed: it starts after it ends.");
        }
        if (first.AssumedYear || last?.AssumedYear == true)
            Notes.Add(new($"Tahun tidak disebut, jadi dipakai {first.Start.Year}.", $"No year is given, so {first.Start.Year} is used."));
        if (first.Open && op is not (Op.Equal or Op.NotEqual))
            throw Unexpected();

        // A DATE can be compared with a day directly. A DATETIME needs the whole day, so the day after is the end.
        bool date = Info(column).BaseType == "date";
        bool day = date && first.IsDay;
        Condition Compared(Op o, DateOnly d) => Comparison(column, o, Day(d));
        Condition Span(DateOnly from, DateOnly to) => LogicalExpression.Combine(LogicalOperator.And, Compared(Op.GreaterOrEqual, from), Compared(Op.Less, to));

        var condition =
            last is not null && day && last.IsDay ? new BetweenExpression(column, Day(first.Start), Day(last.Start), false)
            : last is not null ? Span(first.Start, last.End)
            : op switch
            {
                Op.Greater => day ? Compared(Op.Greater, first.Start) : Compared(Op.GreaterOrEqual, first.End),
                Op.GreaterOrEqual => Compared(Op.GreaterOrEqual, first.Start),
                Op.Less => Compared(Op.Less, first.Start),
                Op.LessOrEqual => day ? Compared(Op.LessOrEqual, first.Start) : Compared(Op.Less, first.End),
                _ when first.Open => Compared(Op.GreaterOrEqual, first.Start),
                _ => day ? Compared(Op.Equal, first.Start) : Span(first.Start, first.End),
            };
        bool negative = negated ^ op == Op.NotEqual;
        // "tahun 2020 atau 2021": a row has one date, so any of them will do, and "bukan tahun 2020 atau 2021" is neither.
        var any = new List<Condition> { condition };
        while (last is null && op is Op.Equal or Op.NotEqual && Another() is { } period)
        {
            if (period.AssumedYear)
                Notes.Add(new($"Tahun tidak disebut, jadi dipakai {period.Start.Year}.", $"No year is given, so {period.Start.Year} is used."));
            any.Add(period.Open ? Compared(Op.GreaterOrEqual, period.Start) : date && period.IsDay ? Compared(Op.Equal, period.Start) : Span(period.Start, period.End));
        }
        condition = LogicalExpression.Combine(LogicalOperator.Or, any);
        return negative ? WithoutNulls(AstWalker.Negate(condition)) : condition;

        Period? Another()
        {
            int start = _pos;
            var word = Current;
            if (Accept(Concept.Or, Concept.And) || IsSymbol(",") && ++_pos > 0)
            {
                Accept(Concept.Or, Concept.And);
                Skip(Concept.From, Concept.In);
                if (!(_describing && word.Concept == Concept.And) && PeriodAt(loose: true) is { } period && !IsTable(At(1)))
                {
                    _pos++;
                    if (word.Concept == Concept.And && !negative)
                        Notes.Add(new($"'{word.Text}' di antara dua waktu dibaca sebagai salah satu dari keduanya.", $"'{word.Text}' between two dates is read as either of them."));
                    return period;
                }
            }
            _pos = start;
            return null;
        }

        static StringLiteral Day(DateOnly d) => new(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }
}
