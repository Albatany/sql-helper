using MySQLPromptAssistant.Core.QueryContext;
using MySQLPromptAssistant.Core.SqlBuilder;

namespace MySQLPromptAssistant.Core.Tests;

public class LanguageTests
{
    public static TheoryData<int, string> Cases()
    {
        var data = new TheoryData<int, string>();
        foreach (var (c, i) in Fixtures.Cases().Select((c, i) => (c, i)))
            data.Add(i, $"{c.Group}: {c.Text}");
        return data;
    }

    [Theory, MemberData(nameof(Cases))]
    public void Fixture(int index, string name)
    {
        Assert.NotEmpty(name);
        var c = Fixtures.Cases()[index];
        var session = Fixtures.Session(c.Schema);
        foreach (var previous in c.After ?? [])
            Assert.Null(session.Interpret(previous).Message);

        var result = session.Interpret(c.Text);

        if (c.Error is not null)
        {
            Assert.Equal((c.Error, null), (result.Code?.ToString(), result.Query));
            Assert.False(string.IsNullOrWhiteSpace(result.Message));
            return;
        }
        Assert.True(result.Query is not null, $"{result.Code}: {result.Message}");
        Assert.Equal(c.Sql, SqlSerializer.ToMultiline(result.Query!));
        Assert.Equal(c.Sql!.Replace('\n', ' '), SqlSerializer.ToSingleLine(result.Query!));
        Assert.Equal(c.Ast, AstText.Of(result.Query!));
        Assert.Equal(c.Interpreted ? Confidence.Interpreted : Confidence.Exact, result.Confidence);
    }

    [Fact]
    public void FixtureCountMeetsTheSpecification()
    {
        var cases = Fixtures.Cases();
        Assert.True(cases.Count(c => c.Schema != "company") >= 50);
        Assert.True(cases.Count(c => c.Schema == "company") >= 10);
    }
}
