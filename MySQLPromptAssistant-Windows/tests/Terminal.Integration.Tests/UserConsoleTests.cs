using TestConsole;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

public class UserConsoleTests
{
    private static ConsoleSession Start(Window window)
    {
        var session = new ConsoleSession([ConsoleSession.TestConsole, "rahasia"], 120, 25, window);
        session.ExpectLine("Sandi: ");
        return session;
    }

    [Theory]
    [InlineData(Window.KeyEvents)]
    [InlineData(Window.PlainText)]
    [InlineData(Window.Classic)]
    public void ASecretIsReadBehindAsterisks(Window window)
    {
        using var session = Start(window);
        session.Type("salah{Ctrl+U}a é{Back}x{LeftArrow}中;");
        session.ExpectLine("Sandi: *****");
        Assert.Equal(0u, session.Look().InputMode & 0x7); // no echo, no line editor, and Ctrl+C is a key
        session.Type("{Enter}");
        session.Expect("isi 0061 0020 0078 4E2D 003B");
        session.ExpectLine("Kunci: ");
        session.Type("{Enter}");
        Assert.Equal(0, session.WaitForExit()); // an empty answer is an answer
        var after = session.Look();
        Assert.Equal((session.Before.InputMode, session.Before.OutputMode), (after.InputMode, after.OutputMode));
        Assert.DoesNotContain(after.Rows, r => r.Contains("salah") || r.Contains(';'));
        Assert.DoesNotContain("salah", session.Output);
    }

    /// <summary>What is typed ahead belongs to the next question, or to the client.</summary>
    [Fact]
    public void KeysAfterEnterAreLeftForTheNextReader()
    {
        using var session = Start(Window.KeyEvents);
        session.Type("ab{Enter}cd{Enter}");
        Assert.Equal(0, session.WaitForExit());
        session.Expect("isi 0061 0062");
        session.Expect("isi 0063 0064");
    }

    [Theory]
    [InlineData(Window.KeyEvents)]
    [InlineData(Window.PlainText)]
    [InlineData(Window.Classic)]
    public void CtrlCCancels(Window window)
    {
        using var session = Start(window);
        session.Type("ab{Ctrl+C}");
        Assert.Equal(3, session.WaitForExit());
        var after = session.Expect("batal");
        Assert.Equal((session.Before.InputMode, session.Before.OutputMode), (after.InputMode, after.OutputMode));
    }
}
