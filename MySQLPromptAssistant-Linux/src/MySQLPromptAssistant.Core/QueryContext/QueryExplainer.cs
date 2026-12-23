using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.SqlBuilder;

namespace MySQLPromptAssistant.Core.QueryContext;

public static class QueryExplainer
{
    public static string Explain(SelectQuery q, Language language)
    {
        string T(string id, string en) => new Wording(id, en).In(language);
        bool qualify = q.Joins.Count > 0;
        string Expr(Expression e) => SqlSerializer.Serialize(e, qualify);
        var items = string.Join(", ", q.Items.Select(i => Describe(i.Expression, qualify, language)));
        var lines = new List<string>
        {
            q.Distinct
                ? T($"Menampilkan nilai unik dari {items} dari tabel {q.From.Name}.", $"Shows the distinct values of {items} from the table {q.From.Name}.")
                : T($"Menampilkan {items} dari tabel {q.From.Name}.", $"Shows {items} from the table {q.From.Name}."),
        };
        foreach (var join in q.Joins)
        {
            var on = string.Join(T(" dan ", " and "), join.On.Select(p => $"{p.Left.Table}.{p.Left.Column} = {p.Right.Table}.{p.Right.Column}"));
            var name = join.Table.Name;
            lines.Add(join.Type switch
            {
                JoinType.Left => T($"Digabung dengan {name} lewat {on}; baris tanpa pasangan di tabel itu tetap tampil.", $"Joined with {name} on {on}; rows without a match there are kept."),
                JoinType.Right => T($"Digabung dengan {name} lewat {on}; semua baris {name} tetap tampil.", $"Joined with {name} on {on}; all rows of {name} are kept."),
                _ => T($"Digabung dengan {name} lewat {on}; hanya baris yang punya pasangan.", $"Joined with {name} on {on}; only rows with a match."),
            });
        }
        if (q.Where is not null)
        {
            var where = SqlSerializer.Serialize(q.Where, qualify);
            lines.Add(T($"Hanya baris yang memenuhi: {where}.", $"Only rows where: {where}."));
        }
        if (q.GroupBy is not null)
        {
            var groups = string.Join(", ", q.GroupBy.Columns.Select(Expr));
            lines.Add(T($"Dikelompokkan per {groups}.", $"Grouped by {groups}."));
        }
        if (q.Having is not null)
        {
            var having = SqlSerializer.Serialize(q.Having.Condition, qualify);
            lines.Add(T($"Hanya kelompok yang memenuhi: {having}.", $"Only groups where: {having}."));
        }
        if (q.OrderBy is { Count: > 0 })
        {
            var order = string.Join(", ", q.OrderBy.Select(o => $"{Expr(o.Expression)} {(o.Descending ? T("(besar ke kecil)", "(high to low)") : T("(kecil ke besar)", "(low to high)"))}"));
            lines.Add(T($"Diurutkan menurut {order}.", $"Sorted by {order}."));
        }
        if (q.Limit is not null)
            lines.Add(T($"Paling banyak {q.Limit.Count} baris.", $"At most {q.Limit.Count} rows."));
        return string.Join('\n', lines);
    }

    private static string Describe(Expression e, bool qualify, Language language)
    {
        string T(string id, string en) => new Wording(id, en).In(language);
        return e switch
        {
            Star { Table: null } => T("semua kolom", "all columns"),
            Star s => T($"semua kolom {s.Table}", $"all columns of {s.Table}"),
            RelatedAggregate { Aggregate.Filter: { } filter } r => Describe(r with { Aggregate = r.Aggregate with { Filter = null } }, true, language)
                + T(" yang memenuhi ", " where ") + SqlSerializer.Serialize(filter, true),
            RelatedAggregate r => Describe(r.Aggregate, true, language) + T($" di {r.Key.Table} untuk tiap baris", $" in {r.Key.Table} for each row"),
            AggregateExpression { Function: AggregateFunction.Count, Argument: Star } => T("banyaknya baris", "the number of rows"),
            AggregateExpression a => a.Function switch
            {
                AggregateFunction.Count => a.Distinct ? T("banyaknya nilai unik ", "the number of distinct ") : T("banyaknya ", "the number of "),
                AggregateFunction.Sum => "total ",
                AggregateFunction.Avg => T("rata-rata ", "the average "),
                AggregateFunction.Max => T("nilai terbesar ", "the highest "),
                _ => T("nilai terkecil ", "the lowest "),
            } + SqlSerializer.Serialize(a.Argument, qualify),
            _ => SqlSerializer.Serialize(e, qualify),
        };
    }
}
