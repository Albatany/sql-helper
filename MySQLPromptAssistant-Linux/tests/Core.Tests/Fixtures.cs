using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MySQLPromptAssistant.Core.QueryContext;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.Tests;

public static partial class Fixtures
{
    public static readonly VocabularyData Vocabulary = VocabularyData.Load();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record SchemaFile(string Name, Dictionary<string, string[]> Tables, string[] ForeignKeys);

    [GeneratedRegex(@"^(\w+): (\w+)\((\w+)\) -> (\w+)\((\w+)\)$")]
    private static partial Regex KeyPattern();

    /// <summary>Columns are written as "name type [pk] [unique] [notnull]".</summary>
    public static DatabaseSchema Schema(string name)
    {
        var file = JsonSerializer.Deserialize<SchemaFile>(Read($"schemas/{name}.json"), Json)!;
        var tables = file.Tables.Select(t => new TableInfo(t.Key, [.. t.Value.Select(c =>
        {
            var p = c.Split(' ');
            return new ColumnInfo(p[0], p[1], !p.Contains("notnull") && !p.Contains("pk"), p.Contains("pk"), p.Contains("unique"));
        })]));
        var keys = file.ForeignKeys.Select(k => KeyPattern().Match(k).Groups)
            .Select(g => new ForeignKey(g[1].Value, g[2].Value, g[4].Value, [(g[3].Value, g[5].Value)]));
        return new(file.Name, [.. tables], [.. keys]);
    }

    public static string Read(string path) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", path));

    public static AssistantSession Session(string schema)
    {
        var session = new AssistantSession(Vocabulary);
        session.UseSchema(Schema(schema));
        return session;
    }

    public sealed record Case(string Group, string Schema, string[]? After, string Text, string? Ast, string? Sql, string? Error, bool Interpreted);

    public static Case[] Cases() => JsonSerializer.Deserialize<Case[]>(Read("natural-language-cases.json"), Json)!;
}

/// <summary>Writes an AST as text, with every column fully qualified and every operator spelled as its node type.</summary>
public static class AstText
{
    public static string Of(SelectQuery q)
    {
        var parts = new List<string>
        {
            $"select{(q.Distinct ? " distinct" : "")} [{Join(q.Items, i => Of(i.Expression) + (i.Alias is null ? "" : $" as {i.Alias}"))}]",
            $"from {q.From.Name}",
        };
        parts.AddRange(q.Joins.Select(j => $"{j.Type} join {j.Table.Name} [{Join(j.On, p => $"{Of(p.Left)} = {Of(p.Right)}")}]"));
        if (q.Where is not null)
            parts.Add($"where {Of(q.Where)}");
        if (q.GroupBy is not null)
            parts.Add($"group [{Join(q.GroupBy.Columns, Of)}]");
        if (q.Having is not null)
            parts.Add($"having {Of(q.Having.Condition)}");
        if (q.OrderBy is { Count: > 0 })
            parts.Add($"order [{Join(q.OrderBy, o => $"{Of(o.Expression)} {(o.Descending ? "desc" : "asc")}")}]");
        if (q.Limit is not null)
            parts.Add($"limit {q.Limit.Count}");
        return string.Join(" | ", parts);
    }

    private static string Join<T>(IEnumerable<T> items, Func<T, string> text) => string.Join(", ", items.Select(text));

    private static string Of(Condition c) => c switch
    {
        LogicalExpression l => $"{l.Operator}({Join(l.Terms, Of)})",
        ComparisonExpression x => $"{x.Operator}({Of(x.Left)}, {Of(x.Right)})",
        LikeExpression x => $"{(x.Negated ? "Not" : "")}{x.Kind}({Of(x.Operand)}, {x.Text})",
        BetweenExpression x => $"{(x.Negated ? "Not" : "")}Between({Of(x.Operand)}, {Of(x.Low)}, {Of(x.High)})",
        InExpression x => $"{(x.Negated ? "Not" : "")}In({Of(x.Operand)}, {Join(x.Values, Of)})",
        NullCheckExpression x => $"{(x.Negated ? "Not" : "")}Null({Of(x.Operand)})",
        _ => throw new InvalidOperationException(),
    };

    private static string Of(Expression e) => e switch
    {
        ColumnRef c => $"{c.Table}.{c.Column}",
        Star s => s.Table is null ? "*" : $"{s.Table}.*",
        NumberLiteral n => "num:" + n.Value.ToString("0.#####", CultureInfo.InvariantCulture),
        StringLiteral s => "str:" + s.Value,
        AggregateExpression a => $"{a.Function}({(a.Distinct ? "distinct " : "")}{Of(a.Argument)})",
        _ => throw new InvalidOperationException(),
    };
}
