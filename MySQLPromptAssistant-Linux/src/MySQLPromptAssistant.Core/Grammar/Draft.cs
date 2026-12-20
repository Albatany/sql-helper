using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlAst;

namespace MySQLPromptAssistant.Core.Grammar;

/// <summary>A query while it is being assembled. <c>*</c> is kept per table here and simplified in <see cref="ToQuery"/>.</summary>
internal sealed class Draft(DatabaseSchema schema, string from)
{
    public string From { get; } = from;
    public bool Distinct { get; set; }
    public List<SelectItem> Items { get; set; } = [];
    public Condition? Where { get; set; }
    public Condition? Having { get; set; }
    public List<ColumnRef> GroupBy { get; set; } = [];
    public List<OrderByItem> OrderBy { get; set; } = [];
    public long? Limit { get; set; }
    public JoinType JoinType { get; set; } = JoinType.Inner;
    public Dictionary<string, JoinType> Joins { get; } = [];

    public static Draft FromQuery(DatabaseSchema schema, SelectQuery query)
    {
        var draft = new Draft(schema, query.From.Name)
        {
            Distinct = query.Distinct,
            Where = query.Where,
            Having = query.Having?.Condition,
            GroupBy = [.. query.GroupBy?.Columns ?? []],
            OrderBy = [.. query.OrderBy ?? []],
            Limit = query.Limit?.Count,
        };
        foreach (var join in query.Joins)
            draft.Joins[join.Table.Name] = join.Type;
        foreach (var item in query.Items)
        {
            if (item.Expression is Star { Table: null })
                draft.Items.AddRange(draft.Joins.Keys.Prepend(draft.From).Select(t => new SelectItem(new Star(t))));
            else if (item.Expression is AggregateExpression { Argument: Star { Table: null } } count)
                draft.Items.Add(item with { Expression = count with { Argument = new Star(draft.From) } });
            else
                draft.Items.Add(item);
        }
        return draft;
    }

    public IEnumerable<Expression> Expressions() =>
        Items.Select(i => i.Expression).Concat(Where.Expressions()).Concat(GroupBy).Concat(Having.Expressions()).Concat(OrderBy.Select(o => o.Expression));

    public void AddCondition(Condition condition)
    {
        var terms = condition is LogicalExpression { Operator: LogicalOperator.And } and ? and.Terms : [condition];
        foreach (var term in terms)
        {
            if (term.HasAggregate())
                Having = LogicalExpression.Combine(LogicalOperator.And, Having, term);
            else
                Where = LogicalExpression.Combine(LogicalOperator.And, Where, term);
        }
    }

    public SelectQuery ToQuery()
    {
        // Every grouped column is shown; a total without its group name is useless.
        foreach (var (column, i) in GroupBy.Select((c, i) => (c, i)))
        {
            if (!Items.Any(item => item.Expression == column))
                Items.Insert(Math.Min(i, Items.Count), new(column));
        }

        var tables = Expressions().Select(e => e.Table()).OfType<string>().Concat(Joins.Keys).Where(t => t != From).Distinct().ToList();
        var joins = RelationshipResolver.Connect(schema, From, tables, t => Joins.GetValueOrDefault(t, JoinType));

        var stars = Items.Where(i => i.Expression is Star).Select(i => ((Star)i.Expression).Table).ToList();
        bool everything = stars.Count == Items.Count && joins.All(j => stars.Contains(j.Table.Name));
        bool outer = joins.Any(j => j.Type != JoinType.Inner);
        Expression Final(Expression e) => e is AggregateExpression { Argument: Star { Table: { } t } } a ? a with { Argument = CountArgument(t, outer) } : e;
        Condition? FinalCondition(Condition? c) => c switch
        {
            LogicalExpression l => l with { Terms = [.. l.Terms.Select(t => FinalCondition(t)!)] },
            ComparisonExpression x => x with { Left = Final(x.Left) },
            BetweenExpression x => x with { Operand = Final(x.Operand) },
            InExpression x => x with { Operand = Final(x.Operand) },
            _ => c,
        };

        return new SelectQuery(
            everything ? [new(new Star())] : [.. Items.Select(i => i with { Expression = Final(i.Expression) })],
            new(From), joins, Where,
            GroupBy.Count > 0 ? new(GroupBy) : null,
            Having is null ? null : new(FinalCondition(Having)!),
            [.. OrderBy.Select(o => o with { Expression = Final(o.Expression) })],
            Limit is { } n ? new(n) : null, Distinct);
    }

    /// <summary>With an outer join COUNT(*) also counts the row that stands for "no match", so the primary key is counted instead.</summary>
    private Expression CountArgument(string table, bool outer)
    {
        if (!outer && table == From)
            return new Star();
        var keys = schema.Find(table)!.Columns.Where(c => c.PrimaryKey).ToList();
        return keys.Count == 1 ? new ColumnRef(table, keys[0].Name)
            : throw new RequestException(DiagnosticCode.Ambiguous, $"Tabel {table} tidak punya primary key tunggal. Sebutkan kolom yang dihitung.");
    }
}
