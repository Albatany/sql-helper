using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MySQLPromptAssistant.Core;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlBuilder;
using MySQLPromptAssistant.Core.Validation;

namespace MySQLPromptAssistant.Ai;

/// <param name="Sql">Checked and ready to be typed; null if the model gave none.</param>
/// <param name="Comment">What the model says about it, or why there is no SQL.</param>
public sealed record AiAnswer(CheckedSql? Sql, string Comment);

/// <summary>Lets a model write the SQL. Its answer is untrusted text until <see cref="SqlGuard"/> has read it.</summary>
public static partial class AiTranslator
{
    [GeneratedRegex("<think>.*?(</think>|$)", RegexOptions.Singleline)]
    private static partial Regex Thinking();

    [GeneratedRegex(@"```(?:(?:my)?sql\b)?(.*?)(?:```|$)", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Block();

    [GeneratedRegex(@"^\s*\(*\s*(?:SELECT|WITH)\s", RegexOptions.IgnoreCase)]
    private static partial Regex Bare();

    /// <param name="previous">The SQL that "urutkan" or "only the ones from Jakarta" refers to.</param>
    /// <exception cref="AiException">The service gave no answer.</exception>
    /// <exception cref="RequestException">The SQL is refused, even after the model was told why and tried again.</exception>
    public static async Task<AiAnswer> TranslateAsync(AiClient client, string request, DatabaseSchema schema, CheckedSql? previous, DateOnly today, CancellationToken cancel)
    {
        var turns = new List<string> { (previous is null ? "" : $"Previous query:\n{previous.SingleLine}\n\n") + "Request: " + request };
        while (true)
        {
            var reply = await client.AskAsync(Instructions(schema, today), turns, cancel);
            var (sql, comment) = Read(reply);
            if (sql is null)
                return new(null, comment);
            try
            {
                return new(SqlGuard.Check(sql, schema), comment);
            }
            catch (RequestException e) when (turns.Count == 1)
            {
                turns.Add(reply);
                turns.Add($"That query was refused: {e.Wording.En} Answer again in the same format with a corrected query.");
            }
        }
    }

    private static (string? Sql, string Comment) Read(string reply)
    {
        var text = Thinking().Replace(reply, "");
        var block = Block().Match(text);
        if (!block.Success && Bare().IsMatch(text))
            return (text, "");
        var comment = AiClient.Clean((block.Success ? text.Remove(block.Index, block.Length) : text).Replace("CANNOT:", "").Replace("**", ""), 500);
        return (block.Success ? block.Groups[1].Value : null, comment);
    }

    /// <summary>Everything the model learns: the structure of the database, never its rows.</summary>
    /// <remarks>shortcut: sends every table with every request; choose the tables first if schemas with hundreds of them become too slow or too expensive.</remarks>
    private static string Instructions(DatabaseSchema schema, DateOnly today)
    {
        var text = new StringBuilder($"""
            You turn a request, written in Indonesian or English, into one MySQL SELECT statement. A person reads it and decides whether to run it.

            Answer with the statement in a ```sql block, followed by one short sentence in the language of the request: what the result shows, and any assumption you made.

            Rules:
            - One statement for MySQL 8 that starts with SELECT or WITH. Nothing that changes data, no INTO, no FOR UPDATE, no variables.
            - Use only the tables and columns below, spelled exactly like that. If something is missing, do not invent it.
            - With more than one table, write the table or its alias before every column.
            - Texts in single quotes, names without quotes or in backquotes. Join texts with CONCAT, never with || or +.
            - If the request builds on the previous query, change that query. Otherwise ignore it.
            - If a SELECT on these tables cannot answer the request, or it asks to change data, write no SQL. Answer one line in the language of the request: CANNOT: the reason.

            Today is {today.ToString("dddd, yyyy-MM-dd", CultureInfo.InvariantCulture)}.

            Database {SqlSerializer.Identifier(schema.Name)}:

            """);
        foreach (var table in schema.Tables)
        {
            var columns = table.Columns.Select(c => $"{SqlSerializer.Identifier(c.Name)} {c.DataType}{(c.Nullable ? "" : " not null")}");
            var key = string.Join(", ", table.Columns.Where(c => c.PrimaryKey).Select(c => SqlSerializer.Identifier(c.Name)));
            text.Append($"{SqlSerializer.Identifier(table.Name)} ({string.Join(", ", columns)}{(key == "" ? "" : $", primary key ({key})")})\n");
        }
        foreach (var key in schema.ForeignKeys)
        {
            string Side(string name, IEnumerable<string> columns) => $"{SqlSerializer.Identifier(name)}({string.Join(", ", columns.Select(SqlSerializer.Identifier))})";
            text.Append($"{Side(key.Table, key.Columns.Select(c => c.Column))} references {Side(key.ReferencedTable, key.Columns.Select(c => c.Referenced))}\n");
        }
        return text.ToString();
    }
}
