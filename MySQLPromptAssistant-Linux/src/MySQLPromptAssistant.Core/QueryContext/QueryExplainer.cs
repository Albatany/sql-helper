using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.SqlBuilder;

namespace MySQLPromptAssistant.Core.QueryContext;

public static class QueryExplainer
{
    public static string Explain(SelectQuery q)
    {
        bool qualify = q.Joins.Count > 0;
        string Expr(Expression e) => SqlSerializer.Serialize(e, qualify);
        var lines = new List<string>
        {
            $"Menampilkan {(q.Distinct ? "nilai unik dari " : "")}{string.Join(", ", q.Items.Select(i => Describe(i.Expression, qualify)))} dari tabel {q.From.Name}.",
        };
        foreach (var join in q.Joins)
        {
            var on = string.Join(" dan ", join.On.Select(p => $"{p.Left.Table}.{p.Left.Column} = {p.Right.Table}.{p.Right.Column}"));
            lines.Add($"Digabung dengan {join.Table.Name} lewat {on}" + join.Type switch
            {
                JoinType.Left => "; baris tanpa pasangan di tabel itu tetap tampil.",
                JoinType.Right => $"; semua baris {join.Table.Name} tetap tampil.",
                _ => "; hanya baris yang punya pasangan.",
            });
        }
        if (q.Where is not null)
            lines.Add($"Hanya baris yang memenuhi: {SqlSerializer.Serialize(q.Where, qualify)}.");
        if (q.GroupBy is not null)
            lines.Add($"Dikelompokkan per {string.Join(", ", q.GroupBy.Columns.Select(Expr))}.");
        if (q.Having is not null)
            lines.Add($"Hanya kelompok yang memenuhi: {SqlSerializer.Serialize(q.Having.Condition, qualify)}.");
        if (q.OrderBy is { Count: > 0 })
            lines.Add($"Diurutkan menurut {string.Join(", ", q.OrderBy.Select(o => $"{Expr(o.Expression)} {(o.Descending ? "(besar ke kecil)" : "(kecil ke besar)")}"))}.");
        if (q.Limit is not null)
            lines.Add($"Paling banyak {q.Limit.Count} baris.");
        return string.Join('\n', lines);
    }

    private static string Describe(Expression e, bool qualify) => e switch
    {
        Star { Table: null } => "semua kolom",
        Star s => $"semua kolom {s.Table}",
        AggregateExpression { Function: AggregateFunction.Count, Argument: Star } => "banyaknya baris",
        AggregateExpression a => a.Function switch
        {
            AggregateFunction.Count => a.Distinct ? "banyaknya nilai unik " : "banyaknya ",
            AggregateFunction.Sum => "total ",
            AggregateFunction.Avg => "rata-rata ",
            AggregateFunction.Max => "nilai terbesar ",
            _ => "nilai terkecil ",
        } + SqlSerializer.Serialize(a.Argument, qualify),
        _ => SqlSerializer.Serialize(e, qualify),
    };
}
