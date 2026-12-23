using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.Grammar;

/// <summary>Follow-ups that add to, remove from or replace parts of the last query.</summary>
internal sealed partial class RequestParser
{
    /// <summary>Finishes a follow-up that named something else to show. Nothing named means that only the rows were changed.</summary>
    private void ShowInstead(List<SelectItem> shown)
    {
        bool grouped = _draft.GroupBy.Count > 0;
        if (_draft.Items.Count == 0 && !_countRows)
        {
            _draft.Items = shown;
            return;
        }
        if (_draft.Items.Count == 0)
        {
            var column = shown is [{ Expression: ColumnRef only }] ? only : null;
            if (grouped || _draft.Distinct && column is null)
                throw new RequestException(DiagnosticCode.Ambiguous, "Apa yang dihitung? Query terakhir sudah dikelompokkan.", "What should be counted? The last query is already grouped.");
            _draft.Items.Add(new(_draft.Distinct ? new AggregateExpression(AggregateFunction.Count, column!, true) : new AggregateExpression(AggregateFunction.Count, new Star(_draft.From))));
        }
        // A join that was only there to show a column has done its work.
        foreach (var table in _draft.Joins.Keys.Where(t => !_draft.Expressions().Any(e => e.Table() == t)).ToList())
            _draft.Joins.Remove(table);
        if (grouped || !_draft.Items.Any(i => i.Expression is AggregateExpression a && a.Table() == _draft.From))
            return;
        // LIMIT would apply to the one row with the total, not to the rows that were shown.
        if (_draft.Limit is { } limit)
        {
            throw new RequestException(DiagnosticCode.Unsupported, $"Query terakhir dibatasi {limit} baris, dan menghitung dari sebagian baris belum didukung. Hapus batasannya dulu, atau tulis permintaan baru.",
                $"The last query is limited to {limit} rows, and calculating over part of the rows is not supported. Remove the limit first, or write a new request.");
        }
        _draft.OrderBy = [];
        _draft.Distinct = false;
    }

    /// <summary>"bagaimana dengan 'Bandung'", "what about last month", "in 2021 instead": the last question with another value.</summary>
    private void ParseSubstitution()
    {
        Skip(Concept.Where, Concept.With);
        if (LooksLikeCondition())
        {
            var condition = ParseOr()!;
            var columns = condition.Expressions().ToHashSet();
            _draft.Conditions.RemoveAll(t => t.Expressions().Any() && t.Expressions().All(columns.Contains));
            if (_draft.Conditions.Count > 0)
                Notes.Add(new("Kondisi lain dari query terakhir tetap dipakai.", "The other conditions of the last query still apply."));
            _draft.Add(condition);
            return;
        }
        int start = _pos;
        Skip(Concept.From, Concept.In);
        if (!IsValue(Current) && Current.Number is null)
        {
            _pos = start;
            _showing = _separated = true; // "bagaimana dengan emailnya"
            return;
        }
        var fits = _draft.Conditions.SelectMany(c => c.Expressions()).OfType<ColumnRef>().Distinct()
            .Where(c => KindOf(c) == (IsValue(Current) ? ColumnKind.Text : ColumnKind.Numeric) || KindOf(c) == ColumnKind.Temporal && PeriodAt(loose: true) is not null).ToList();
        if (fits.Count != 1)
        {
            throw IsValue(Current) ? ValueWithoutColumn(Current) : new RequestException(DiagnosticCode.Ambiguous,
                $"Angka mana yang diganti dengan {Current.Text}? Tulis kondisinya dengan lengkap.", $"Which number should become {Current.Text}? Write the condition in full.");
        }
        Substitute(fits[0]);
    }

    /// <summary>Puts the value at this position in place of the one the column is compared with now. The comparison itself stays.</summary>
    private void Substitute(ColumnRef column)
    {
        var old = _draft.Conditions.Where(t => t.Expressions().Contains(column)).ToList();
        Condition changed;
        if (KindOf(column) == ColumnKind.Temporal && PeriodAt(loose: true) is { } period)
        {
            _pos++;
            changed = ReadPeriod(column, Op.Equal, false, period);
        }
        else
        {
            var value = ReadLiteral(column);
            changed = old switch
            {
                [ComparisonExpression { Right: Literal } c] => c with { Right = value },
                [LikeExpression c] when value is StringLiteral text => c with { Text = text.Value },
                [LogicalExpression or InExpression] => Comparison(column, Op.Equal, value),
                _ => throw new RequestException(DiagnosticCode.Ambiguous, $"Kondisi pada {column.Column} tidak hanya punya satu nilai. Tulis kondisi yang baru dengan lengkap.",
                    $"The condition on {column.Column} has more than one value. Write the new condition in full."),
            };
        }
        int place = _draft.Conditions.IndexOf(old[0]);
        _draft.Conditions.RemoveAll(old.Contains);
        _draft.Conditions.InsertRange(place, changed.Terms());
    }

    private bool ParseReverse()
    {
        _pos++;
        Skip();
        Accept(Concept.OrderNoun, Concept.OrderBy);
        if (_draft.OrderBy.Count == 0)
            throw Nothing("pengurutan", "sorting");
        _draft.OrderBy = [.. _draft.OrderBy.Select(o => o with { Descending = !o.Descending })];
        return true;
    }

    private bool ParseAdd()
    {
        _pos++;
        Skip(Concept.ColumnNoun);
        if (Accept(Concept.OrderNoun))
        {
            _draft.OrderBy.AddRange(ParseOrder());
            return true;
        }
        if (Accept(Concept.LimitNoun))
            return ParseLimitValue();
        if (Is(Concept.GroupNoun))
            return ParseGroup();
        if (!LooksLikeCondition())
            _showing = _separated = true;
        return true;
    }

    private bool ParseLimitValue()
    {
        Skip(Concept.Into, Concept.Until);
        if (Current.Number is not { } number)
            throw new RequestException(DiagnosticCode.MissingValue, "Jumlah baris untuk batasan belum disebut. Contoh: batasi 10 data", "The number of rows is missing. For example: limit 10");
        SetLimit(number, Current);
        _pos++;
        while (Accept(Concept.Data, Concept.Top, Concept.Noise))
        {
        }
        return true;
    }

    private bool ParseRemove()
    {
        _pos++;
        Skip();
        bool all = Accept(Concept.All);
        Skip();
        switch (Current.Concept)
        {
            case Concept.OrderNoun or Concept.OrderBy:
                _pos++;
                _draft.OrderBy = _draft.OrderBy.Count > 0 ? [] : throw Nothing("pengurutan", "sorting");
                return true;
            case Concept.LimitNoun or Concept.Limit:
                _pos++;
                _draft.Limit = _draft.Limit is not null ? null : throw Nothing("batasan", "limit");
                return true;
            case Concept.GroupNoun:
                _pos++;
                if (_draft.GroupBy.Count == 0)
                    throw Nothing("pengelompokan", "grouping");
                _draft.Items.RemoveAll(i => _draft.GroupBy.Contains(i.Expression));
                _draft.GroupBy = [];
                // What was about the groups has no meaning without them.
                _draft.OrderBy.Clear();
                if (_draft.Conditions.RemoveAll(c => c.HasAggregate()) > 0)
                    Notes.Add(new("Kondisi untuk kelompok ikut dihapus.", "The condition on the groups is removed too."));
                return true;
            case Concept.ConditionNoun:
                _pos++;
                Skip(Concept.From);
                RemoveConditions(all, ParseColumn());
                return true;
        }
        Skip(Concept.ColumnNoun);
        if (Current.Columns.Count == 0)
            return false;
        if (At(1).Concept == Concept.ConditionNoun)
        {
            RemoveConditions(all, ParseColumn()); // "remove the salary condition"
            _pos++;
            return true;
        }
        do
        {
            var column = ParseColumn()!;
            Accept(Concept.ColumnNoun); // "remove the salary column"
            Leave(column);
        }
        while (AcceptSeparator(() => Current.Columns.Count > 0, Concept.And));
        if (_draft.Items.Count == 0)
            throw new RequestException(DiagnosticCode.Grammar, "Query harus menampilkan paling sedikit satu kolom.", "A query must show at least one column.");
        return true;
    }

    /// <summary>Takes a column out of what is shown; "*" is written out first.</summary>
    private void Leave(ColumnRef column)
    {
        if (_draft.GroupBy.Contains(column))
        {
            throw new RequestException(DiagnosticCode.InvalidGrouping, $"Kolom {column.Column} dipakai untuk pengelompokan, jadi harus tampil. Tulis 'hapus pengelompokan' untuk menghapusnya.",
                $"The column {column.Column} forms the groups, so it must be shown. Write 'remove the grouping' to drop it.");
        }
        if (_draft.Items.Count == 0)
            _draft.Items.Add(new(new Star(_draft.From)));
        int star = _draft.Items.FindIndex(i => i.Expression is Star s && s.Table == column.Table);
        if (star >= 0)
        {
            _draft.Items.RemoveAt(star);
            _draft.Items.InsertRange(star, schema.Find(column.Table)!.Columns.Select(c => new SelectItem(new ColumnRef(column.Table, c.Name))));
        }
        if (_draft.Items.RemoveAll(i => i.Expression.Column() == column) == 0)
            throw new RequestException(DiagnosticCode.UnknownColumn, $"Kolom {column.Column} tidak ada di daftar kolom yang ditampilkan.", $"The column {column.Column} is not among the columns shown.");
        if (!_draft.Expressions().Any(e => e.Table() == column.Table))
            _draft.Joins.Remove(column.Table);
    }

    private static RequestException Nothing(string id, string en) =>
        new(DiagnosticCode.NoContext, $"Query terakhir tidak punya {id}.", $"The last query has no {en}.");

    /// <summary>Removes one condition. With several present, the request must say which one, or "semua".</summary>
    private void RemoveConditions(bool all, ColumnRef? column)
    {
        var terms = _draft.Conditions;
        if (terms.Count == 0)
            throw Nothing("kondisi", "condition");
        var removed = column is null ? [.. terms] : terms.Where(t => t.Expressions().ToList() is { Count: > 0 } e && e.All(x => x.Column() == column)).ToList();
        if (removed.Count == 0)
        {
            throw new RequestException(DiagnosticCode.UnknownColumn, $"Tidak ada kondisi tersendiri untuk kolom {column!.Column}.",
                $"There is no separate condition for the column {column.Column}.");
        }
        // "tanggal >= ... AND tanggal < ..." is one condition to the user.
        bool sameColumn = terms.Select(t => t.Expressions().FirstOrDefault()?.Column()).Distinct().ToList() is [not null];
        if (column is null && !all && terms.Count > 1 && !sameColumn)
        {
            var example = terms.Select(t => t.Expressions().FirstOrDefault()?.Column()?.Column).FirstOrDefault(c => c is not null);
            throw new RequestException(DiagnosticCode.Ambiguous,
                $"Ada {terms.Count} kondisi. Tulis 'semua kondisi' atau sebutkan kolomnya, misalnya 'kondisi {example}'.",
                $"There are {terms.Count} conditions. Write 'all conditions', or name the column, for example 'the condition on {example}'.");
        }
        terms.RemoveAll(removed.Contains);
    }

    private bool ParseReplace()
    {
        _pos++;
        Skip();
        bool all = Accept(Concept.All);
        Skip();
        if (Current.Number is not null)
            return ParseLimitValue(); // "make it 20"
        if (Current.Quoted is { } old)
        {
            // "ganti 'Jakarta' jadi 'Bandung'"
            var column = _draft.Conditions.Where(c => c is ComparisonExpression { Right: StringLiteral s } && s.Value.Equals(old, StringComparison.OrdinalIgnoreCase)
                    || c is LikeExpression l && l.Text.Equals(old, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Expressions().First().Column()).FirstOrDefault()
                ?? throw new RequestException(DiagnosticCode.NoContext, $"Nilai '{old}' tidak ada di kondisi query terakhir.", $"The value '{old}' is not in the conditions of the last query.");
            _pos++;
            Skip(Concept.Into, Concept.Until, Concept.With);
            Substitute(column);
            return true;
        }
        switch (Current.Concept)
        {
            case Concept.ConditionNoun:
                _pos++;
                Skip(Concept.From);
                RemoveConditions(all, ParseColumn());
                Skip(Concept.Into, Concept.Until, Concept.Where);
                return LooksLikeCondition() ? ParseWhere() : throw new RequestException(DiagnosticCode.MissingValue, "Kondisi pengganti belum ditulis.", "The new condition is missing.");
            case Concept.OrderNoun or Concept.OrderBy:
                _pos++;
                Skip(Concept.Into, Concept.Until);
                _draft.OrderBy = ParseOrder();
                return true;
            case Concept.LimitNoun or Concept.Limit:
                _pos++;
                return ParseLimitValue();
            case Concept.GroupNoun:
                _draft.Items.RemoveAll(i => _draft.GroupBy.Contains(i.Expression));
                _draft.GroupBy = [];
                _pos++;
                Skip(Concept.Into, Concept.Until);
                _pos--;
                return ParseGroup();
            default:
                return false;
        }
    }
}
