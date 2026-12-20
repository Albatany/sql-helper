namespace MySQLPromptAssistant.Core.SqlAst;

public abstract record Expression;

public sealed record ColumnRef(string Table, string Column) : Expression;

/// <summary><c>*</c> when <see cref="Table"/> is null, otherwise <c>table.*</c>.</summary>
public sealed record Star(string? Table = null) : Expression;

public abstract record Literal : Expression;
public sealed record NumberLiteral(decimal Value) : Literal;
public sealed record StringLiteral(string Value) : Literal;

public enum AggregateFunction { Count, Sum, Avg, Min, Max }

public sealed record AggregateExpression(AggregateFunction Function, Expression Argument, bool Distinct = false) : Expression;

public abstract record Condition;

public enum ComparisonOperator { Equal, NotEqual, Greater, GreaterOrEqual, Less, LessOrEqual }

public sealed record ComparisonExpression(Expression Left, ComparisonOperator Operator, Literal Right) : Condition;

public enum LikeKind { Contains, StartsWith, EndsWith }

/// <summary><see cref="Text"/> is the plain text to look for; the serializer adds and escapes wildcards.</summary>
public sealed record LikeExpression(Expression Operand, LikeKind Kind, string Text, bool Negated) : Condition;

public sealed record BetweenExpression(Expression Operand, Literal Low, Literal High, bool Negated) : Condition;
public sealed record InExpression(Expression Operand, IReadOnlyList<Literal> Values, bool Negated) : Condition;
public sealed record NullCheckExpression(Expression Operand, bool Negated) : Condition;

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
public sealed record GroupByClause(IReadOnlyList<ColumnRef> Columns);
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
    public static IEnumerable<Expression> Expressions(this Condition? condition) => condition switch
    {
        null => [],
        LogicalExpression l => l.Terms.SelectMany(Expressions),
        ComparisonExpression c => [c.Left],
        LikeExpression c => [c.Operand],
        BetweenExpression c => [c.Operand],
        InExpression c => [c.Operand],
        NullCheckExpression c => [c.Operand],
        _ => throw new InvalidOperationException(condition.GetType().Name),
    };

    public static bool HasAggregate(this Condition? condition) => condition.Expressions().Any(e => e is AggregateExpression);

    public static ColumnRef? Column(this Expression expression) => expression switch
    {
        ColumnRef c => c,
        AggregateExpression { Argument: ColumnRef c } => c,
        _ => null,
    };

    public static string? Table(this Expression expression) => expression switch
    {
        Star s => s.Table,
        AggregateExpression { Argument: Star s } => s.Table,
        _ => expression.Column()?.Table,
    };
}
