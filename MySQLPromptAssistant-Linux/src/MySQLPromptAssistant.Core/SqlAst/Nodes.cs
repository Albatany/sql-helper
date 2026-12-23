using MySQLPromptAssistant.Core.SchemaModels;

namespace MySQLPromptAssistant.Core.SqlAst;

public abstract record Expression;

public sealed record ColumnRef(string Table, string Column) : Expression;

/// <summary><c>*</c> when <see cref="Table"/> is null, otherwise <c>table.*</c>.</summary>
public sealed record Star(string? Table = null) : Expression;

public abstract record Literal : Expression;
public sealed record NumberLiteral(decimal Value) : Literal;
public sealed record StringLiteral(string Value) : Literal;

public enum AggregateFunction { Count, Sum, Avg, Min, Max }

/// <param name="Filter">Which rows count: "pesanan tahun ini". Only for rows of another table; see <see cref="RelatedAggregate"/>.</param>
public sealed record AggregateExpression(AggregateFunction Function, Expression Argument, bool Distinct = false, Condition? Filter = null) : Expression;

/// <summary>The aggregate over a whole table, for comparisons: <c>(SELECT AVG(gaji) FROM pegawai)</c>.</summary>
public sealed record TableAggregate(AggregateExpression Aggregate) : Expression;

/// <summary>The aggregate over the rows that point to this row: <c>(SELECT COUNT(*) FROM pegawai WHERE pegawai.kode_bagian = bagian.kode_bagian)</c>.</summary>
/// <param name="Joins">What the filter needs besides the rows themselves: "nilai di mapel 'Fisika'".</param>
public sealed record RelatedAggregate(AggregateExpression Aggregate, ForeignKey Key, IReadOnlyList<JoinClause>? Joins = null) : Expression;

public enum DatePart { Day, Month, Year }

/// <summary>Groups dates by day, month or year.</summary>
public sealed record DatePartExpression(DatePart Part, ColumnRef Column) : Expression;

/// <summary>Refers to a selected item by its alias. Only for ORDER BY.</summary>
public sealed record AliasRef(string Alias) : Expression;

public abstract record Condition;

public enum ComparisonOperator { Equal, NotEqual, Greater, GreaterOrEqual, Less, LessOrEqual }

/// <param name="Right">A literal, another column, or a <see cref="TableAggregate"/>.</param>
public sealed record ComparisonExpression(Expression Left, ComparisonOperator Operator, Expression Right) : Condition;

public enum LikeKind { Contains, StartsWith, EndsWith }

/// <summary><see cref="Text"/> is the plain text to look for; the serializer adds and escapes wildcards.</summary>
public sealed record LikeExpression(Expression Operand, LikeKind Kind, string Text, bool Negated) : Condition;

public sealed record BetweenExpression(Expression Operand, Literal Low, Literal High, bool Negated) : Condition;
public sealed record InExpression(Expression Operand, IReadOnlyList<Literal> Values, bool Negated) : Condition;
public sealed record NullCheckExpression(Expression Operand, bool Negated) : Condition;

/// <summary>True when rows of <c>Key.Table</c> point to this row. A filter limits which of those rows count.</summary>
/// <param name="Joins">What the filter needs besides the rows themselves: "nilai di mapel 'Fisika'".</param>
public sealed record ExistsExpression(ForeignKey Key, bool Negated, Condition? Filter = null, IReadOnlyList<JoinClause>? Joins = null) : Condition;

public enum LogicalOperator { And, Or }

public sealed record LogicalExpression(LogicalOperator Operator, IReadOnlyList<Condition> Terms) : Condition
{
    /// <summary>Joins conditions, merging nested terms that use the same operator.</summary>
    public static Condition Combine(LogicalOperator op, params IEnumerable<Condition?> terms)
    {
        var flat = terms.OfType<Condition>()
            .SelectMany(t => t is LogicalExpression l && l.Operator == op ? l.Terms : [t]).ToList();
        return flat.Count == 1 ? flat[0] : new LogicalExpression(op, flat);
    }
}

public sealed record SelectItem(Expression Expression, string? Alias = null);
public sealed record TableReference(string Name);

public enum JoinType { Inner, Left, Right }

public sealed record JoinClause(JoinType Type, TableReference Table, IReadOnlyList<(ColumnRef Left, ColumnRef Right)> On);

/// <param name="Columns">Columns, or <see cref="DatePartExpression"/>.</param>
public sealed record GroupByClause(IReadOnlyList<Expression> Columns);
public sealed record HavingClause(Condition Condition);
public sealed record OrderByItem(Expression Expression, bool Descending);
public sealed record LimitClause(long Count);

public sealed record SelectQuery(
    IReadOnlyList<SelectItem> Items,
    TableReference From,
    IReadOnlyList<JoinClause> Joins,
    Condition? Where = null,
    GroupByClause? GroupBy = null,
    HavingClause? Having = null,
    IReadOnlyList<OrderByItem>? OrderBy = null,
    LimitClause? Limit = null,
    bool Distinct = false);

public static class AstWalker
{
    /// <summary>The operands of a condition. The right side counts only when it is a column of the query itself.</summary>
    public static IEnumerable<Expression> Expressions(this Condition? condition) => condition switch
    {
        null or ExistsExpression => [],
        LogicalExpression l => l.Terms.SelectMany(Expressions),
        ComparisonExpression { Right: ColumnRef right } c => [c.Left, right],
        ComparisonExpression c => [c.Left],
        LikeExpression c => [c.Operand],
        BetweenExpression c => [c.Operand],
        InExpression c => [c.Operand],
        NullCheckExpression c => [c.Operand],
        _ => throw new InvalidOperationException(condition.GetType().Name),
    };

    /// <summary>The conditions joined by AND at the top.</summary>
    public static IEnumerable<Condition> Terms(this Condition? condition) =>
        condition switch { null => [], LogicalExpression { Operator: LogicalOperator.And } and => and.Terms, _ => [condition] };

    public static bool HasAggregate(this Condition? condition) => condition.Expressions().Any(e => e is AggregateExpression);

    public static ColumnRef? Column(this Expression expression) => expression switch
    {
        ColumnRef c => c,
        AggregateExpression { Argument: ColumnRef c } => c,
        DatePartExpression d => d.Column,
        _ => null,
    };

    /// <summary>The table an expression needs in FROM. Subqueries bring their own.</summary>
    public static string? Table(this Expression expression) => expression switch
    {
        Star s => s.Table,
        AggregateExpression { Argument: Star s } => s.Table,
        _ => expression.Column()?.Table,
    };

    public static Condition Negate(Condition condition) => condition switch
    {
        LogicalExpression l => new LogicalExpression(l.Operator == LogicalOperator.And ? LogicalOperator.Or : LogicalOperator.And, [.. l.Terms.Select(Negate)]),
        ComparisonExpression c => c with
        {
            Operator = c.Operator switch
            {
                ComparisonOperator.Equal => ComparisonOperator.NotEqual,
                ComparisonOperator.NotEqual => ComparisonOperator.Equal,
                ComparisonOperator.Greater => ComparisonOperator.LessOrEqual,
                ComparisonOperator.GreaterOrEqual => ComparisonOperator.Less,
                ComparisonOperator.Less => ComparisonOperator.GreaterOrEqual,
                _ => ComparisonOperator.Greater,
            },
        },
        LikeExpression c => c with { Negated = !c.Negated },
        BetweenExpression c => c with { Negated = !c.Negated },
        InExpression c => c with { Negated = !c.Negated },
        NullCheckExpression c => c with { Negated = !c.Negated },
        ExistsExpression c => c with { Negated = !c.Negated },
        _ => throw new InvalidOperationException(condition.GetType().Name),
    };

    /// <summary>Applies <paramref name="change"/> to every operand of a condition.</summary>
    public static Condition Map(this Condition condition, Func<Expression, Expression> change) => condition switch
    {
        LogicalExpression l => l with { Terms = [.. l.Terms.Select(t => t.Map(change))] },
        ComparisonExpression c => c with { Left = change(c.Left) },
        BetweenExpression c => c with { Operand = change(c.Operand) },
        InExpression c => c with { Operand = change(c.Operand) },
        LikeExpression c => c with { Operand = change(c.Operand) },
        NullCheckExpression c => c with { Operand = change(c.Operand) },
        _ => condition,
    };
}
