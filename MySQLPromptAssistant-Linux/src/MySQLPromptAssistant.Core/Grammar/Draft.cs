using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.SqlBuilder;

namespace MySQLPromptAssistant.Core.Grammar;

/// <summary>
/// A query while it is being assembled. The parser only records what was asked; what depends on the whole request, such as
/// whether a count needs GROUP BY or a subquery, is decided once in <see cref="ToQuery"/>.
/// </summary>
internal sealed class Draft(DatabaseSchema schema, string from, Language language)
{
    public string From { get; } = from;
    public bool Distinct { get; set; }
    public List<SelectItem> Items { get; set; } = [];
    public List<Condition> Conditions { get; } = [];
    public List<Expression> GroupBy { get; set; } = [];
    public List<OrderByItem> OrderBy { get; set; } = [];
    public long? Limit { get; set; }
    public JoinType JoinType { get; set; } = JoinType.Inner;
    public Dictionary<string, JoinType> Joins { get; } = [];

    /// <summary>Inside EXISTS it does not matter how often a row is found, so plain joins will do.</summary>
    private bool _rowsMayRepeat;

    public static Draft FromQuery(DatabaseSchema schema, SelectQuery query, Language language)
    {
        var draft = new Draft(schema, query.From.Name, language)
        {
            Distinct = query.Distinct,
            GroupBy = [.. query.GroupBy?.Columns ?? []],
            OrderBy = [.. (query.OrderBy ?? []).Select(o => o with { Expression = Asked(o.Expression) })],
            Limit = query.Limit?.Count,
        };
        var related = query.Where.Terms().OfType<ExistsExpression>().Where(e => !e.Negated).ToList();
        draft.Conditions.AddRange(query.Where.Terms().Concat(query.Having?.Condition.Terms() ?? [])
            .SelectMany(c => c is ExistsExpression { Negated: false, Filter: { } filter } e && related.Count(o => o.Key == e.Key) == 1 ? filter.Terms() : [c.Map(Asked)]));
        foreach (var join in query.Joins)
            draft.Joins[join.Table.Name] = join.Type;
        foreach (var item in query.Items)
        {
            if (item.Expression is Star { Table: null })
                draft.Items.AddRange(draft.Joins.Keys.Prepend(draft.From).Select(t => new SelectItem(new Star(t))));
            else
                draft.Items.Add(item with { Expression = Asked(item.Expression) });
        }
        return draft;

        // What was asked for, before ToQuery decided how to write it.
        Expression Asked(Expression e) => e switch
        {
            AliasRef a => Asked(query.Items.First(i => i.Alias == a.Alias).Expression),
            RelatedAggregate r => r.Aggregate,
            AggregateExpression { Argument: Star { Table: null } } count => count with { Argument = new Star(query.From.Name) },
            _ => e,
        };
    }

    public IEnumerable<Expression> Expressions() =>
        Items.Select(i => i.Expression).Concat(Conditions.SelectMany(c => c.Expressions())).Concat(GroupBy).Concat(OrderBy.Select(o => o.Expression));

    public void Add(Condition condition) => Conditions.AddRange(condition.Terms());

    public SelectQuery ToQuery()
    {
        GroupImplicitly();

        // Every grouped column is shown; a total without its group name is useless.
        foreach (var (group, i) in GroupBy.Select((g, i) => (g, i)))
        {
            if (!Items.Any(item => item.Expression == group))
                Items.Insert(Math.Min(i, Items.Count), new(group, group is DatePartExpression d ? PartName(d.Part, language) : null));
        }

        var items = Items.Select(i => Related(i.Expression) is { } r ? new SelectItem(r, i.Alias ?? NameFor(r)) : i).ToList();
        var orderBy = OrderBy.Select(o => Related(o.Expression) is { } r ? o with { Expression = Shown(items, r) } : o).ToList();
        var shown = items.Select(i => i.Expression).Concat(GroupBy).Concat(orderBy.Select(o => o.Expression)).Select(e => e.Table()).Concat(Joins.Keys).OfType<string>().ToHashSet();
        var asked = shown.ToHashSet();
        // "nama siswa dan nama mapelnya" has one row per nilai, although no column of nilai is shown.
        shown.UnionWith(RelationshipResolver.Connect(schema, From, shown.ToList(), _ => JoinType).Select(j => j.Table.Name));
        // "..., yang punya nilai di bawah 60" is then about that nilai.
        var known = Conditions.SelectMany(c => c is ExistsExpression { Negated: false } e && shown.Contains(e.Key.Table) && !asked.Contains(e.Key.Table) ? e.Filter.Terms() : [c]);
        var conditions = WithoutRepeats(LogicalOperator.And, [.. known.Select(c => c.Map(e => Related(e) ?? e))], shown).ConvertAll(Linked);

        var tables = shown.Concat(conditions.SelectMany(c => c.Expressions()).Select(e => e.Table()).OfType<string>())
            .Concat(conditions.SelectMany(References)).Where(t => t != From).Distinct().ToList();
        // "di bagian 'Keuangan' atau gajinya di atas 5 juta": an inner join would lose whoever has no bagian.
        var optional = conditions.OfType<LogicalExpression>().Select(c => c.Expressions().Select(e => e.Table()).Distinct().ToList()).Where(t => t.Count > 1).SelectMany(t => t).ToHashSet();
        var joins = RelationshipResolver.Connect(schema, From, tables, t => Joins.TryGetValue(t, out var type) ? type : optional.Contains(t) ? JoinType.Left : JoinType);
        bool outer = joins.Any(j => j.Type != JoinType.Inner);
        Expression Final(Expression e) => e is AggregateExpression { Argument: Star { Table: { } t } } a ? a with { Argument = CountArgument(t, outer) } : e;

        var stars = items.Where(i => i.Expression is Star).Select(i => ((Star)i.Expression).Table).ToList();
        bool everything = stars.Count == items.Count && joins.All(j => stars.Contains(j.Table.Name));
        var where = conditions.Where(c => !c.HasAggregate()).ToList();
        var having = conditions.Where(c => c.HasAggregate()).Select(c => c.Map(Final)).ToList();

        return new SelectQuery(
            everything ? [new(new Star())] : [.. items.Select(i => i with { Expression = Final(i.Expression) })],
            new(From), joins,
            where.Count > 0 ? LogicalExpression.Combine(LogicalOperator.And, where) : null,
            GroupBy.Count > 0 ? new(GroupBy) : null,
            having.Count > 0 ? new(LogicalExpression.Combine(LogicalOperator.And, having)) : null,
            [.. orderBy.Select(o => o with { Expression = Final(o.Expression) })],
            Limit is { } n ? new(n) : null, Distinct);
    }

    /// <summary>The joins and conditions of a subquery on the rows that point here: "nilai di bawah 60 di mapel 'Fisika'".</summary>
    private SelectQuery Inside(ForeignKey key, Condition? filter, bool rowsMayRepeat)
    {
        var inner = new Draft(schema, key.Table, language) { _rowsMayRepeat = rowsMayRepeat };
        inner.Conditions.AddRange(filter.Terms());
        return inner.ToQuery();
    }

    private Condition Linked(Condition condition)
    {
        if (condition is LogicalExpression l)
            return l with { Terms = [.. l.Terms.Select(Linked)] };
        if (condition is not ExistsExpression { Filter: not null } exists)
            return condition;
        var inside = Inside(exists.Key, exists.Filter, rowsMayRepeat: true);
        return exists with { Filter = inside.Where, Joins = inside.Joins };
    }

    private static IEnumerable<string> References(Condition condition) => condition switch
    {
        LogicalExpression l => l.Terms.SelectMany(References),
        ExistsExpression e => [e.Key.ReferencedTable],
        _ => [],
    };

    /// <summary>
    /// "bagian yang pegawainya bergaji di atas 10 juta" asks whether there is one. A join would list the bagian once for
    /// every such pegawai, so conditions on rows that point here become EXISTS, unless those rows are shown as well.
    /// </summary>
    private List<Condition> WithoutRepeats(LogicalOperator op, IReadOnlyList<Condition> terms, HashSet<string> shown)
    {
        if (_rowsMayRepeat)
            return [.. terms];
        var result = new List<Condition>();
        foreach (var group in terms.GroupBy(t => (object?)Pointing(t) ?? Same(t) ?? t))
        {
            if (group.Key is ForeignKey key)
                result.Add(new ExistsExpression(key, false, LogicalExpression.Combine(op, group.Select(t => t is ExistsExpression e ? e.Filter : t))));
            else
                result.Add(group.Key is LogicalExpression l ? LogicalExpression.Combine(l.Operator, WithoutRepeats(l.Operator, l.Terms, shown)) : (Condition)group.Key!);
        }
        return result;

        // The first step to rows of which there can be several for one row here, on the way to the table that the condition is about.
        ForeignKey? Pointing(Condition c) => !c.HasAggregate() && !HasExists(c) && c.Expressions().Select(e => e.Table()).Distinct().ToList() is [{ } table] && !shown.Contains(table)
            && table != From ? RelationshipResolver.Path(schema, [From, .. shown.Where(t => t != From)], table).FirstOrDefault(s => s.Key.Table == s.Next).Key : null;

        // "yang memesan bulan lalu, totalnya di atas 100": both are about the same pesanan.
        object? Same(Condition c) => c is ExistsExpression { Negated: false } e && terms.Any(t => Pointing(t) == e.Key)
            && (op == LogicalOperator.And ? terms.OfType<ExistsExpression>().Count(o => !o.Negated && o.Key == e.Key) == 1 : e.Filter is not null) ? e.Key : null;

        static bool HasExists(Condition c) => c is ExistsExpression || c is LogicalExpression l && l.Terms.Any(HasExists);
    }

    /// <summary>
    /// "kota dengan pegawai terbanyak", "cities with more than 2 employees": columns are shown and rows are counted, so the
    /// rows are grouped by those columns, and the number that was asked about is shown too.
    /// </summary>
    private void GroupImplicitly()
    {
        var counted = Conditions.SelectMany(c => c.Expressions()).Concat(OrderBy.Select(o => o.Expression))
            .OfType<AggregateExpression>().Where(a => Related(a) is null).Distinct().ToList();
        if (GroupBy.Count > 0 || counted.Count == 0 || Items.Count == 0 || Items.Any(i => i.Expression is not ColumnRef))
            return;
        GroupBy = [.. Items.Select(i => i.Expression)];
        Items.AddRange(counted.Select(a => new SelectItem(a)));
    }

    /// <summary>
    /// "bagian dan jumlah pegawainya": rows that point to the ones listed are counted per row. A subquery keeps the rows
    /// that have none, which a join would drop. With an explicit GROUP BY an ordinary aggregate is meant.
    /// </summary>
    private RelatedAggregate? Related(Expression expression)
    {
        if (GroupBy.Count > 0 || expression is not AggregateExpression a || a.Table() is not { } child || child == From)
            return null;
        var keys = schema.Keys(child, From);
        return keys.Count switch
        {
            0 => null,
            1 when a.Filter is null => new(a, keys[0]),
            1 when Inside(keys[0], a.Filter, rowsMayRepeat: false) is var inside => new(a with { Filter = inside.Where }, keys[0], inside.Joins),
            _ => throw RelationshipResolver.Ambiguous(From, child, keys.Select(k => new[] { k })),
        };
    }

    /// <summary>Whatever the rows are ranked by is also shown.</summary>
    private AliasRef Shown(List<SelectItem> items, RelatedAggregate ranking)
    {
        // The same SQL is the same number. The records hold lists, so two of them that mean the same are not equal.
        var sql = SqlSerializer.Serialize(ranking, true);
        int index = items.FindIndex(i => i.Expression is RelatedAggregate r && SqlSerializer.Serialize(r, true) == sql);
        if (index < 0)
        {
            items.Add(new(ranking, NameFor(ranking)));
            index = items.Count - 1;
        }
        return new(items[index].Alias!);
    }

    private string NameFor(RelatedAggregate r)
    {
        bool english = language == Language.English;
        var subject = r.Aggregate.Column()?.Column ?? r.Key.Table;
        bool date = r.Aggregate.Column() is { } c && schema.Find(c.Table)!.Find(c.Column)!.Kind == ColumnKind.Temporal;
        var name = r.Aggregate.Function switch
        {
            AggregateFunction.Count => english ? $"{subject}_count" : $"jumlah_{subject}",
            AggregateFunction.Sum => $"total_{(subject.StartsWith("total", StringComparison.OrdinalIgnoreCase) ? r.Key.Table : subject)}",
            AggregateFunction.Avg => english ? $"average_{subject}" : $"rata_rata_{subject}",
            AggregateFunction.Max => english ? $"{(date ? "latest" : "highest")}_{subject}" : $"{subject}_{(date ? "terakhir" : "tertinggi")}",
            _ => english ? $"{(date ? "earliest" : "lowest")}_{subject}" : $"{subject}_{(date ? "terawal" : "terendah")}",
        };
        // An alias must not hide a real column of the same name.
        return schema.Find(From)!.Find(name) is null ? name : name + "_";
    }

    internal static string PartName(DatePart part, Language language) => (part, language) switch
    {
        (DatePart.Month, Language.English) => "month",
        (DatePart.Month, _) => "bulan",
        (DatePart.Year, Language.English) => "year",
        (DatePart.Year, _) => "tahun",
        (_, Language.English) => "day",
        _ => "hari",
    };

    /// <summary>With an outer join COUNT(*) also counts the row that stands for "no match", so the primary key is counted instead.</summary>
    private Expression CountArgument(string table, bool outer)
    {
        if (!outer && table == From)
            return new Star();
        var keys = schema.Find(table)!.Columns.Where(c => c.PrimaryKey).ToList();
        return keys.Count == 1 ? new ColumnRef(table, keys[0].Name)
            : throw new RequestException(DiagnosticCode.Ambiguous,
                $"Tabel {table} tidak punya primary key tunggal. Sebutkan kolom yang dihitung.",
                $"The table {table} has no single primary key. Name the column to count.");
    }
}
