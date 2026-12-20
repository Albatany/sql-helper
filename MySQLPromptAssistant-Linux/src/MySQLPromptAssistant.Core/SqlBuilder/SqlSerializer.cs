using System.Globalization;
using MySQLPromptAssistant.Core.SqlAst;

namespace MySQLPromptAssistant.Core.SqlBuilder;

public static class SqlSerializer
{
    /// <summary>One clause per line, for display.</summary>
    public static string ToMultiline(SelectQuery query) => string.Join('\n', Clauses(query)) + ";";

    /// <summary>The same SQL without line breaks, for the client's input line: a line break there means Enter.</summary>
    public static string ToSingleLine(SelectQuery query) => string.Join(' ', Clauses(query)) + ";";

    private static IEnumerable<string> Clauses(SelectQuery q)
    {
        // Column names are qualified only when more than one table is involved.
        bool qualify = q.Joins.Count > 0;
        string Expr(Expression e) => Serialize(e, qualify);

        yield return (q.Distinct ? "SELECT DISTINCT " : "SELECT ")
            + string.Join(", ", q.Items.Select(i => Expr(i.Expression) + (i.Alias is null ? "" : $" AS {Identifier(i.Alias)}")));
        yield return $"FROM {Identifier(q.From.Name)}";
        foreach (var join in q.Joins)
        {
            var on = join.On.Select(p => $"{Serialize(p.Left, true)} = {Serialize(p.Right, true)}");
            yield return $"{join.Type.ToString().ToUpperInvariant()} JOIN {Identifier(join.Table.Name)} ON {string.Join(" AND ", on)}";
        }
        if (q.Where is not null)
            yield return $"WHERE {Serialize(q.Where, qualify)}";
        if (q.GroupBy is not null)
            yield return $"GROUP BY {string.Join(", ", q.GroupBy.Columns.Select(Expr))}";
        if (q.Having is not null)
            yield return $"HAVING {Serialize(q.Having.Condition, qualify)}";
        if (q.OrderBy is { Count: > 0 })
            yield return $"ORDER BY {string.Join(", ", q.OrderBy.Select(o => Expr(o.Expression) + (o.Descending ? " DESC" : " ASC")))}";
        if (q.Limit is not null)
            yield return $"LIMIT {q.Limit.Count.ToString(CultureInfo.InvariantCulture)}";
    }

    public static string Serialize(Condition condition, bool qualify)
    {
        string Expr(Expression e) => Serialize(e, qualify);
        string Not(bool negated) => negated ? "NOT " : "";
        return condition switch
        {
            LogicalExpression l => string.Join(l.Operator == LogicalOperator.And ? " AND " : " OR ", l.Terms.Select(t =>
                // AND binds tighter than OR, so only an OR inside an AND needs parentheses.
                l.Operator == LogicalOperator.And && t is LogicalExpression { Operator: LogicalOperator.Or }
                    ? $"({Serialize(t, qualify)})" : Serialize(t, qualify))),
            ComparisonExpression c => $"{Expr(c.Left)} {Symbol(c.Operator)} {Expr(c.Right)}",
            LikeExpression c => $"{Expr(c.Operand)} {Not(c.Negated)}LIKE {Quote(LikePattern(c))}",
            BetweenExpression c => $"{Expr(c.Operand)} {Not(c.Negated)}BETWEEN {Expr(c.Low)} AND {Expr(c.High)}",
            InExpression c => $"{Expr(c.Operand)} {Not(c.Negated)}IN ({string.Join(", ", c.Values.Select(Expr))})",
            NullCheckExpression c => $"{Expr(c.Operand)} IS {Not(c.Negated)}NULL",
            _ => throw new InvalidOperationException(condition.GetType().Name),
        };
    }

    public static string Serialize(Expression expression, bool qualify) => expression switch
    {
        ColumnRef c => qualify ? $"{Identifier(c.Table)}.{Identifier(c.Column)}" : Identifier(c.Column),
        Star { Table: null } => "*",
        Star s => $"{Identifier(s.Table!)}.*",
        NumberLiteral n => n.Value.ToString("0.############################", CultureInfo.InvariantCulture),
        StringLiteral s => Quote(s.Value),
        AggregateExpression a => $"{a.Function.ToString().ToUpperInvariant()}({(a.Distinct ? "DISTINCT " : "")}{Serialize(a.Argument, qualify)})",
        _ => throw new InvalidOperationException(expression.GetType().Name),
    };

    public static string Symbol(ComparisonOperator op) => op switch
    {
        ComparisonOperator.Equal => "=",
        ComparisonOperator.NotEqual => "!=",
        ComparisonOperator.Greater => ">",
        ComparisonOperator.GreaterOrEqual => ">=",
        ComparisonOperator.Less => "<",
        _ => "<=",
    };

    public static string Identifier(string name)
    {
        bool plain = name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '$')
            && !char.IsAsciiDigit(name[0]) && !ReservedWords.All.Contains(name);
        return plain ? name : $"`{name.Replace("`", "``")}`";
    }

    /// <summary>Doubling the quote is safe in every sql_mode; a backslash-escaped quote is not.</summary>
    private static string Quote(string value)
    {
        if (value.Any(char.IsControl))
            throw new ArgumentException("control characters are not allowed in values");
        return $"'{value.Replace("\\", "\\\\").Replace("'", "''")}'";
    }

    private static string LikePattern(LikeExpression like)
    {
        var text = like.Text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        return like.Kind switch
        {
            LikeKind.StartsWith => text + "%",
            LikeKind.EndsWith => "%" + text,
            _ => "%" + text + "%",
        };
    }
}
