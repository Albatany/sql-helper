using System.Text;
using MySQLPromptAssistant.WindowsTerminal.TerminalOutput;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

public class AssistantScreenTests
{
    private const string Input = "\r\e[Knlp ~> x";

    private readonly StringBuilder _written = new();
    private readonly AssistantScreen _screen;

    public AssistantScreenTests() => _screen = new(s => _written.Append(s));

    /// <summary>What a terminal of this size shows after the last complete drawing.</summary>
    private Screen Shown(int columns = 20, int rows = 6)
    {
        var screen = new Screen(rows, columns);
        screen.Feed(Encoding.UTF8.GetBytes(_written.ToString()));
        return screen;
    }

    private void Open(string text, int columns = 20, int rows = 6)
    {
        _screen.Open(columns, rows);
        _screen.Print(text);
        _screen.Draw(Input);
    }

    [Fact]
    public void TheConversationIsOnTheSecondScreen()
    {
        Assert.False(_screen.IsOpen);
        Open("halo\ndunia");
        Assert.True(_screen.IsOpen);
        Assert.StartsWith("\e[?1049h", _written.ToString());
        Assert.Equal(["halo", "dunia", "nlp ~> x", "", "", ""], Shown().Rows);
        Assert.Equal("nlp ~> x", Shown().CurrentRow);
        _screen.Close();
        Assert.False(_screen.IsOpen);
        Assert.EndsWith("\e[?1049l", _written.ToString());
    }

    [Fact]
    public void TheEndIsVisibleWhenTheWindowIsFull()
    {
        Open("1\n2\n3\n4\n5\n6\n7");
        Assert.Equal(["3", "4", "5", "6", "7", "nlp ~> x"], Shown().Rows);
        Assert.Equal("nlp ~> x", Shown().CurrentRow);
    }

    [Fact]
    public void LongLinesWrapAndStayComplete()
    {
        const string sql = "SELECT `nama` FROM `pegawai` WHERE `gaji` > 5000000;";
        Open("a\n" + sql + "\nb");
        Assert.Equal(["a", sql[..20], sql[20..40], sql[40..], "b", "nlp ~> x"], Shown().Rows);
        // The terminal wraps the line itself, so it knows that this is one line when the user copies it.
        Assert.Contains(sql, _written.ToString());
    }

    [Fact]
    public void WideCharactersTakeTwoCells()
    {
        Open(new string('中', 15), columns: 11);
        // Five fit into 11 cells. The simple terminal model counts one cell each, so look at where the input is drawn.
        Assert.Contains("\e[4;1H" + Input, _written.ToString());
    }

    [Fact]
    public void EarlierLinesCanBeScrolledTo()
    {
        Open(string.Join('\n', Enumerable.Range(1, 12)));
        _screen.Scroll(3);
        _screen.Draw(Input);
        Assert.Equal(["5", "6", "7", "8", "9", "nlp ~> x"], Shown().Rows);
        _screen.Scroll(100);
        _screen.Draw(Input);
        Assert.Equal(["1", "2", "3", "4", "5", "nlp ~> x"], Shown().Rows);
        _screen.Scroll(-1);
        _screen.Draw(Input);
        Assert.Equal(["2", "3", "4", "5", "6", "nlp ~> x"], Shown().Rows);
        _screen.Scroll(-100);
        _screen.Draw(Input);
        Assert.Equal(["8", "9", "10", "11", "12", "nlp ~> x"], Shown().Rows);
    }

    [Fact]
    public void TypingAndAnswersReturnToTheEnd()
    {
        Open(string.Join('\n', Enumerable.Range(1, 12)));
        _screen.Scroll(5);
        _screen.Draw(Input);
        _screen.DrawInput("\r\e[Knlp ~> xy");
        Assert.Equal(["8", "9", "10", "11", "12", "nlp ~> xy"], Shown().Rows);

        _screen.Scroll(5);
        _screen.Draw(Input);
        _screen.Print("13");
        _screen.Draw(Input);
        Assert.Equal(["9", "10", "11", "12", "13", "nlp ~> x"], Shown().Rows);
    }

    [Fact]
    public void TypingRedrawsOnlyTheInputLine()
    {
        Open("halo");
        int before = _written.Length;
        _screen.DrawInput("\r\e[Knlp ~> xy");
        Assert.Equal("\e[2;1H\r\e[Knlp ~> xy", _written.ToString()[before..]);
        Assert.Equal(["halo", "nlp ~> xy", "", "", "", ""], Shown().Rows);
    }

    [Fact]
    public void ANewSizeWrapsAnew()
    {
        Open("0123456789abcdefghij", columns: 20);
        _screen.Resize(10, 4);
        _written.Clear();
        _screen.Draw(Input);
        Assert.Equal(["0123456789", "abcdefghij", "nlp ~> x", ""], Shown(10, 4).Rows);
        _screen.Resize(10, 1);
        _written.Clear();
        _screen.Draw(Input);
        Assert.Equal(["nlp ~> x"], Shown(10, 1).Rows);
    }

    [Fact]
    public void TheConversationIsStillThereTheNextTime()
    {
        Open("pertama");
        _screen.Close();
        Open("kedua");
        Assert.Equal(["pertama", "kedua", "nlp ~> x", "", "", ""], Shown().Rows);
    }

    /// <summary>The comment of a model is foreign text. It must not steer the terminal.</summary>
    [Fact]
    public void TextCannotContainControlSequences()
    {
        Open("model: \e[2Jbahaya\a\tx\r\ny\u009b31m");
        Assert.DoesNotContain("\e[2J", _written.ToString());
        Assert.DoesNotContain("\a", _written.ToString());
        Assert.DoesNotContain("\u009b", _written.ToString());
        Assert.Equal(["model:  [2Jbahaya  x", "", "y 31m"], Shown().Rows[..3].Select(r => r.TrimEnd()));
    }

    [Fact]
    public void NothingIsPrintedForAnEmptyText()
    {
        Open("");
        Assert.Equal("nlp ~> x", Shown().Rows[0]);
    }

    [Fact]
    public void TheMemoryIsLimited()
    {
        _screen.Open(20, 6);
        for (int i = 0; i < 5000; i++)
            _screen.Print("baris " + i);
        _screen.Scroll(100_000);
        _screen.Draw(Input);
        Assert.Equal("baris 4000", Shown().Rows[0]);
    }
}
