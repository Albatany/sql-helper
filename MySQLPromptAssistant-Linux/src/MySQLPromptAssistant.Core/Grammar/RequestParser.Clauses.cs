using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.Grammar;

/// <summary>Limits, groups, order, joins and exceptions.</summary>
internal sealed partial class RequestParser
{
    /// <summary>"batasi 10 data", "maksimal 10 baris", "top 5", "only 5" and, before what is counted, "5 pegawai" or "3 lowest".</summary>
    private bool ParseLimit()
    {
        int start = _pos;
        bool explicitLimit = Is(Concept.Limit, Concept.Top), top = Is(Concept.Top);
        bool bound = Is(Concept.BoundMax);
        if (explicitLimit || bound)
            _pos++;
        if (explicitLimit)
            Skip(Concept.Into, Concept.Until, Concept.Limit, Concept.BoundMax, Concept.Top);
        if (Current.Number is not { } number)
        {
            _pos = start;
            if (!Is(Concept.Limit))
                return false;
            // "hanya nama", "only this month", "the paid ones only"
            bool only = OnlyWords.Contains(Current.Text.ToLowerInvariant());
            _pos++;
            Skip(Concept.All);
            if (only ? !End || start > 0 : !End && (Current.IsEntity || Current.Values.Count > 0 || AtAggregate() || Is(Concept.Where, Concept.With, Concept.Show, Concept.Distinct, Concept.HasNo, Concept.Not)))
                return true;
            _pos = start;
            throw new RequestException(DiagnosticCode.MissingValue, "Jumlah baris untuk batasan belum disebut. Contoh: batasi 10 data",
                "The number of rows is missing. For example: limit 10");
        }
        int next = 1;
        while (At(next).Concept is Concept.Noise)
            next++;
        var after = At(next);
        bool counted = after.Concept is Concept.Data or Concept.Top or Concept.High or Concept.Low || after.Tables.Count > 0 || after.Values.Count > 0
            || after.Columns.Any(c => c.Column.IsBoolean) && IsTable(At(next + 1))
            || _followUp && after.Concept == Concept.Where && At(next + 1).Concept is Concept.High or Concept.Low; // "3 yang termahal"
        bool ranked = after.Columns.Count > 0 && At(next + 1).Concept is Concept.High or Concept.Low;
        bool alone = after == EndOfInput && (bound || _followUp);
        bool named = after.Columns.Count > 0 && _draft.Items.Count == 0 && !bound; // "3 kota dengan pegawai terbanyak"
        if (!explicitLimit && !counted && !ranked && !alone && !named)
        {
            _pos = start;
            return false;
        }
        SetLimit(number, Current);
        _pos++;
        _top |= top;
        while (Accept(Concept.Data, Concept.Top, Concept.Noise, Concept.Unit))
            _top |= _lexemes[_pos - 1].Concept == Concept.Top;
        if (_draft.Items.Count > 0 && IsTable(Current) && !IsValue(At(1)) && OneTable(Current).Name == _draft.From)
            _pos++;
        return true;
    }

    // ---- groups ----

    private bool ParseGroup()
    {
        int start = _pos;
        bool by = Is(Concept.By);
        _pos++;
        Skip(Concept.By, Concept.GroupBy, Concept.ColumnNoun, Concept.From, Concept.All);
        if (by && !_draft.Items.Any(i => i.Expression is AggregateExpression))
        {
            // "top 5 employees by salary"
            if (_top && ParseMeasure(many: true) is { } measure)
            {
                bool lowest = Is(Concept.Low, Concept.Asc);
                Accept(Concept.High, Concept.Low, Concept.Desc, Concept.Asc);
                _draft.OrderBy.Add(new(measure, !lowest));
                return true;
            }
            var word = _lexemes[start].Text;
            throw new RequestException(DiagnosticCode.Ambiguous,
                $"'{word}' di sini tidak jelas. Tulis 'urutkan berdasarkan ...' atau 'kelompokkan berdasarkan ...'.",
                $"'{word}' is not clear here. Write 'sort by ...' or 'group by ...'.");
        }
        var groups = new List<Expression>();
        do
        {
            Skip(Concept.ColumnNoun, Concept.All);
            groups.Add(ParseGroupKey(start > 0 ? Moment(_lexemes[start - 1], _draft.From) : null) ?? throw Unexpected());
        }
        while (AcceptSeparator(() => (Current.IsEntity || TimeUnitHere() is not null) && !LooksLikeCondition(), Concept.And));
        _draft.GroupBy.AddRange(groups.Except(_draft.GroupBy));
        return true;
    }

    private TimeUnit? TimeUnitHere() => Current.IsUnknown && vocabulary.TimeUnits.TryGetValue(Current.Text.ToLowerInvariant(), out var unit) ? unit : null;

    /// <param name="moment">"shipped per month" counts by the shipped_at, not by the date of the order.</param>
    private Expression? ParseGroupKey(ColumnRef? moment)
    {
        // "per bulan", "by year"
        if (TimeUnitHere() is { } unit)
        {
            var word = Current.Text;
            if (unit == TimeUnit.Week)
                throw new RequestException(DiagnosticCode.Unsupported, "Pengelompokan per minggu belum didukung. Pakai per hari, per bulan atau per tahun.",
                    "Grouping by week is not supported. Use day, month or year.");
            _pos++;
            var part = unit switch { TimeUnit.Day => DatePart.Day, TimeUnit.Month => DatePart.Month, _ => DatePart.Year };
            return new DatePartExpression(part, moment ?? DateColumn(null) ?? throw NoDate(word));
        }
        return ParseColumn() ?? ParseGroupTable();
    }

    /// <summary>"per bagian" where bagian is a table: groups by the foreign key that points to it.</summary>
    private ColumnRef? ParseGroupTable()
    {
        if (Current.Tables.Count == 0)
            return null;
        var table = TakeTable().Name;
        var keys = schema.Keys(_draft.From, table).Where(k => k.Columns.Count == 1).ToList();
        if (keys.Count != 1)
        {
            var example = $"{table}.{schema.Find(table)!.Columns[0].Name}";
            throw new RequestException(DiagnosticCode.Ambiguous,
                $"Kolom pengelompokan untuk tabel {table} tidak jelas. Sebutkan kolomnya, misalnya 'per {example}'.",
                $"It is not clear which column of {table} to group by. Name the column, for example 'per {example}'.");
        }
        var column = keys[0].Columns[0].Column;
        Notes.Add(new($"'per {table}' dikelompokkan dengan kolom {_draft.From}.{column}.", $"'per {table}' is grouped by the column {_draft.From}.{column}."));
        return new(_draft.From, column);
    }

    private RequestException NoDate(string word) => new(DiagnosticCode.MissingValue,
        $"Tabel {_draft.From} tidak punya kolom tanggal untuk '{word}'.", $"The table {_draft.From} has no date column for '{word}'.");

    // ---- order ----

    /// <summary>"urutkan ...", and without that word "gaji tertinggi dulu", "highest first", "descending".</summary>
    private bool ParseOrderClause()
    {
        if (Accept(Concept.OrderBy))
        {
            _draft.OrderBy = ParseOrder();
            return true;
        }
        if (Is(Concept.High, Concept.Low) && At(1).Concept != Concept.Top)
            return false;
        _draft.OrderBy = ParseOrder();
        return true;
    }

    private List<OrderByItem> ParseOrder()
    {
        _sorting = true;
        try
        {
            return ParseOrderItems();
        }
        finally
        {
            _sorting = false;
        }
    }

    private List<OrderByItem> ParseOrderItems()
    {
        var items = new List<OrderByItem>();
        while (true)
        {
            Skip(Concept.By, Concept.From, Concept.Where, Concept.ColumnNoun, Concept.Data, Concept.All, Concept.With);
            bool? leading = null;
            string? hint = null;
            // "dari gaji tertinggi" names the column first, "dari yang termurah" only implies it.
            if (Is(Concept.Desc, Concept.Asc) || Is(Concept.High, Concept.Low) && !AtAggregate())
            {
                leading = Is(Concept.Desc, Concept.High);
                hint = Current.ImpliedColumn;
                _pos++;
                Accept(Concept.Top);
                Skip(Concept.By, Concept.From, Concept.Where);
            }
            else if (Is(Concept.High, Concept.Low))
            {
                leading = Is(Concept.High); // "urutkan tertinggi gaji"
                _pos++;
                Skip(Concept.From);
            }

            bool atMeasure = AtAggregate() || Current.IsEntity && !LooksLikeCondition();
            var expression = (atMeasure ? ParseMeasure(many: true) : null) ?? (leading is null || items.Count > 0 ? null : hint is null ? DefaultMeasure() : ImpliedColumn(hint));
            if (expression is null)
            {
                if (items.Count > 0)
                    return items;
                throw new RequestException(DiagnosticCode.MissingValue, "Kolom untuk pengurutan belum disebut. Contoh: urutkan berdasarkan gaji tertinggi",
                    "The column to sort by is missing. For example: sort by salary descending");
            }
            Skip(Concept.Where, Concept.From);
            // "sort by salary, highest first"
            if (IsSymbol(",") && At(1) is { ImpliedColumn: null, Concept: Concept.High or Concept.Low or Concept.Desc or Concept.Asc } && (At(2) == EndOfInput || At(2).Concept == Concept.Top))
                _pos++;
            bool descending = leading ?? false;
            if (Is(Concept.High, Concept.Low, Concept.Desc, Concept.Asc))
            {
                descending = Is(Concept.High, Concept.Desc);
                _pos++;
                Accept(Concept.Top);
            }
            var once = OncePerRow(expression, descending);
            if (once != expression && expression is ColumnRef c)
            {
                Notes.Add(new($"Tiap {_draft.From} ditampilkan sekali, diurutkan menurut {c.Column} yang {(descending ? "terbesar" : "terkecil")} dari {c.Table}-nya.",
                    $"Every row of {_draft.From} is shown once, sorted by the {(descending ? "highest" : "lowest")} {c.Column} of its {c.Table}."));
            }
            items.Add(new(once, descending));

            if (!AcceptSeparator(() => (Accept(Concept.By) || true) && (Current.Columns.Count > 0 || AtAggregate()) && !LooksLikeCondition(), Concept.And, Concept.Then))
                return items;
        }
    }

    /// <summary>"..., urut dari yang terbesar" without a column: the total that is shown, or the column the last condition was about.</summary>
    private Expression? DefaultMeasure()
    {
        if (_draft.Items.Select(i => i.Expression).OfType<AggregateExpression>().ToList() is [var total])
            return total;
        if (_followUp && _draft.OrderBy is [var order])
            return order.Expression; // "descending" after a sorted query
        if (ImpliedOperand() is not ColumnRef column || KindOf(column) == ColumnKind.Text)
            return null;
        Notes.Add(new($"Diurutkan menurut {column.Column}.", $"Sorted by {column.Column}."));
        return column;
    }

    // ---- tables ----

    private bool ParseFrom()
    {
        int start = _pos;
        _pos++;
        SkipFiller();
        // "list of employee names", "the average of ..."
        if (_draft.Items.Count == 0 && _showing && (Current.Columns.Count > 0 || AtAggregate()))
            return true;
        if (AtAdjective())
            return true; // "the average price of active products"
        if (Current.Tables.Count == 0)
        {
            _pos = start;
            // The value itself is what cannot be placed: "pegawai di Jakarta".
            if (IsValue(At(1)))
                _pos++;
            return false;
        }
        int joined = _explicitJoins.Count;
        do
        {
            SkipFiller();
            var table = TakeTable().Name;
            if (table != _draft.From)
                AddJoin(table, _draft.JoinType);
        }
        while (AcceptSeparator(() => IsTable(Current) && !IsValue(At(1)), Concept.And));
        // "pesanan dari pelanggan yang kotanya 'Bogor'": the pelanggan only decides which pesanan
        if (_draft.Items.All(i => i.Expression is Star) && _explicitJoins.Count == joined + 1 && Is(Concept.Where, Concept.With, Concept.From, Concept.In))
        {
            _draft.Joins.Remove(_explicitJoins[joined]);
            _explicitJoins.RemoveAt(joined);
        }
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

    /// <summary>"tampilkan pegawai left join bagian" asks for the columns of both tables.</summary>
    private void AddStarsForExplicitJoins()
    {
        if (_draft.Items.All(i => i.Expression is Star))
        {
            foreach (var table in _explicitJoins.Where(t => !_draft.Items.Any(i => i.Expression.Table() == t)))
                _draft.Items.Add(new(new Star(table)));
        }
    }

    /// <summary>"termasuk pegawai yang tidak punya bagian" keeps all pegawai; "termasuk bagian yang tidak punya pegawai" keeps all bagian.</summary>
    private bool ParseIncluding()
    {
        _pos++;
        Skip(Concept.Where, Concept.All, Concept.Data);
        var keep = Current.Tables.Count > 0 ? TakeTable().Name : _draft.From;
        Skip(Concept.Where, Concept.With);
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

    // ---- exceptions ----

    /// <summary>"semua kolom kecuali email" leaves out columns, "kecuali yang kotanya 'Jakarta'" leaves out rows.</summary>
    private bool ParseExcept()
    {
        if (!Is(Concept.Except))
            return false;
        int start = _pos;
        _pos++;
        SkipFiller();
        if (LooksLikeCondition())
        {
            var condition = AstWalker.Negate(ParseOr()!);
            NoteNulls(condition);
            _draft.Add(condition);
            return true;
        }
        if (Current.Columns.Count == 0)
        {
            if (Current.IsUnknown || Current.Quoted is not null)
                return false;
            _pos = start;
            return false;
        }
        var left = new List<ColumnRef>();
        do
            left.Add(ParseColumn()!);
        while (AcceptSeparator(() => Current.Columns.Count > 0, Concept.And, Concept.Or));

        left.ForEach(Leave);
        return true;
    }
}
