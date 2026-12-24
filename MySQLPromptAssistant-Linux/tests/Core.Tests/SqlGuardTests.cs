using System.Text.Json;
using MySQLPromptAssistant.Core.SqlBuilder;
using MySQLPromptAssistant.Core.Validation;

namespace MySQLPromptAssistant.Core.Tests;

/// <summary>SQL as AI models write it, good and bad. Every accepted one is also run through EXPLAIN on a real server by Database.Tests.</summary>
public class SqlGuardTests
{
    public static TheoryData<string, string?, string?> Cases() => [.. Fixtures.GuardCases().Select(c => (c.Sql, c.Typed, c.Error))];

    [Theory]
    [MemberData(nameof(Cases))]
    public void OnlyOneKnownSelectGetsThrough(string sql, string? typed, string? error)
    {
        if (typed is not null)
        {
            var result = SqlGuard.Check(sql, Fixtures.Schema("shop"));
            Assert.Equal(typed, result.SingleLine);
            Assert.Equal(typed, result.Multiline.Replace('\n', ' '));
            Assert.Equal(typed, SqlGuard.Check(typed, Fixtures.Schema("shop")).SingleLine); // what it writes, it accepts unchanged
            return;
        }
        var refusal = Assert.Throws<RequestException>(() => SqlGuard.Check(sql, Fixtures.Schema("shop")));
        Assert.Equal(error, refusal.Code.ToString());
        Assert.False(string.IsNullOrWhiteSpace(refusal.Wording.Id) || string.IsNullOrWhiteSpace(refusal.Wording.En));
    }

    [Fact]
    public void ThePreviewHasOneLinePerClause() => Assert.Equal("""
        SELECT c.city, COUNT(*) AS n
        FROM customers c
        JOIN orders o ON o.customer_id = c.id
        WHERE o.total > (SELECT AVG(total) FROM orders)
        GROUP BY c.city
        HAVING n > 1
        ORDER BY n DESC
        LIMIT 5;
        """.ReplaceLineEndings("\n"), SqlGuard.Check("select c.city, count(*) as n from customers c join orders o on o.customer_id = c.id where o.total > (select avg(total) from orders) group by c.city having n > 1 order by n desc limit 5",
        Fixtures.Schema("shop")).Multiline);

    /// <summary>The checker must not be stricter than our own generator, whose SQL a server has accepted.</summary>
    [Fact]
    public void AcceptsEverythingTheLanguageEngineWrites()
    {
        foreach (var c in Fixtures.Cases().Where(c => c.Sql is not null))
        {
            var sql = c.Sql!.Replace('\n', ' ');
            Assert.Equal(sql, SqlGuard.Check(sql, Fixtures.Schema(c.Schema)).SingleLine);
        }
    }

    /// <summary>Pieces of good and bad SQL in random order must end in a refusal or in clean text, never in a crash or an endless loop.</summary>
    [Fact]
    public void RandomPiecesNeverCrash()
    {
        var pieces = Fixtures.GuardCases().SelectMany(c => c.Sql.Split(' ')).Concat(["'", "\"", "`", "\\", "/*", "*/", "--", "#", ";", "\0", "\e", "\n", "\ud83d", "(", ")"]).Distinct().ToArray();
        var random = new Random(20261223);
        var schema = Fixtures.Schema("shop");
        int accepted = 0;
        for (int i = 0; i < 200_000; i++)
        {
            var sql = "SELECT " + string.Join(' ', Enumerable.Range(0, random.Next(1, 12)).Select(_ => pieces[random.Next(pieces.Length)]));
            try
            {
                var typed = SqlGuard.Check(sql, schema).SingleLine;
                accepted++;
                Assert.False(typed.Any(char.IsControl), sql);
                Assert.Equal(typed, SqlGuard.Check(typed, schema).SingleLine);
            }
            catch (RequestException)
            {
            }
        }
        Assert.True(accepted > 100, $"{accepted}");
    }

    [Fact]
    public void LengthIsLimited()
    {
        var schema = Fixtures.Schema("shop");
        string Sql(int length) => "SELECT name FROM customers WHERE name = '".PadRight(length - 2, 'x') + "';";
        Assert.Equal(SqlGuard.MaxLength, SqlGuard.Check(Sql(SqlGuard.MaxLength), schema).SingleLine.Length);
        Assert.Throws<RequestException>(() => SqlGuard.Check(Sql(SqlGuard.MaxLength + 1), schema));

        // The typed line counts, not the text the model sent: spaces are added to "1+1" and removed from an indented query.
        Assert.Throws<RequestException>(() => SqlGuard.Check("SELECT 1" + string.Concat(Enumerable.Repeat("+1", 1500)) + " FROM customers", schema));
        Assert.Equal("SELECT id FROM customers;", SqlGuard.Check("SELECT id" + new string(' ', SqlGuard.MaxLength) + "FROM customers", schema).SingleLine);
    }
}
