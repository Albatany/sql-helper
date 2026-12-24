using MySQLPromptAssistant.WindowsTerminal.PromptDetection;
using MySQLPromptAssistant.WindowsTerminal.TerminalInput;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>The rules that protect the user's input line. The states are the ones that were measured with mysql.exe 8.0.46.</summary>
public class PromptDetectorTests
{
    private const uint ReadsALine = 0x7, RunsAQuery = 0x1F7, ReadsAPassword = 0x0;

    private static ConsoleState State(string before = "mysql> ", string after = "", uint mode = ReadsALine, int unread = 0, bool other = false) => new(mode, unread, other, before, after);

    /// <summary>A client that has just printed its first prompt.</summary>
    private static PromptDetector Detector(bool mariaDb = false, params string[] patterns)
    {
        var d = new PromptDetector(patterns, mariaDb, ctrlCClearsLine: !mariaDb);
        d.RowLeft();
        return d;
    }

    private static Refusal After(string keys, bool mariaDb = false, bool newRow = false)
    {
        var d = Detector(mariaDb);
        foreach (var key in Keys.Parse(keys))
            d.KeySent(key);
        if (newRow)
            d.RowLeft();
        return d.Check(State(mariaDb ? "MariaDB [toko]> " : "mysql> "));
    }

    [Theory]
    [InlineData("mysql> ", "", Refusal.None)]
    [InlineData("mysql> ", "      ", Refusal.None)]
    [InlineData("MariaDB [(none)]> ", "", Refusal.None)]
    [InlineData("MariaDB [toko]> ", "", Refusal.None)]
    [InlineData("    -> ", "", Refusal.UnfinishedStatement)]
    [InlineData("    '> ", "", Refusal.UnfinishedStatement)]
    [InlineData("    \"> ", "", Refusal.UnfinishedStatement)]
    [InlineData("    `> ", "", Refusal.UnfinishedStatement)]
    [InlineData("   /*> ", "", Refusal.UnfinishedStatement)]
    [InlineData("mysql> ", "SELECT 1", Refusal.NotEmpty)]          // the cursor was moved to the start of the text
    [InlineData("mysql> SELECT", "", Refusal.UnknownPrompt)]
    [InlineData("mysql>  ", "", Refusal.UnknownPrompt)]            // a space was typed
    [InlineData("mysql>", "", Refusal.UnknownPrompt)]
    [InlineData("| mysql> ", "", Refusal.UnknownPrompt)]           // inside a query result
    [InlineData("toko> ", "", Refusal.UnknownPrompt)]
    [InlineData("", "", Refusal.UnknownPrompt)]
    public void OnlyAnEmptyKnownPromptIsAccepted(string before, string after, Refusal expected) =>
        Assert.Equal(expected, Detector().Check(State(before, after)));

    [Theory]
    [InlineData(ReadsALine, false, Refusal.None)]
    [InlineData(RunsAQuery, false, Refusal.Busy)]
    [InlineData(ReadsAPassword, false, Refusal.Busy)]
    [InlineData(ReadsALine, true, Refusal.None)]
    [InlineData(RunsAQuery, true, Refusal.None)]                   // MariaDB's client sets its mode once and never changes it
    [InlineData(ReadsAPassword, true, Refusal.Busy)]
    public void TheClientMustBeReadingALine(uint mode, bool mariaDb, Refusal expected) => Assert.Equal(expected, Detector(mariaDb).Check(State(mode: mode)));

    [Fact]
    public void AnEmptyRowMeansThatMariaDbIsWorking() => Assert.Equal(Refusal.Busy, Detector(mariaDb: true).Check(State(before: "")));

    [Fact]
    public void KeysThatTheClientHasNotReadMeanBusy() => Assert.Equal(Refusal.Busy, Detector().Check(State(unread: 1)));

    /// <summary>For example cmd.exe after \!, even if its prompt looks the same.</summary>
    [Fact]
    public void AnotherProgramInTheConsoleComesFirst()
    {
        Assert.Equal(Refusal.OtherProgram, Detector().Check(State(other: true)));
        Assert.Equal(Refusal.OtherProgram, Detector().Check(State(other: true, mode: 0x1E7, unread: 3, before: "C:\\>")));
    }

    [Theory]
    [InlineData("", Refusal.None)]
    [InlineData("a", Refusal.NotEmpty)]
    [InlineData(" {Home}", Refusal.NotEmpty)]                      // nothing of this can be seen on the row
    [InlineData("ab{Back}{Back}", Refusal.None)]
    [InlineData("ab{Back}", Refusal.NotEmpty)]
    [InlineData("{Back}{Back}", Refusal.None)]
    [InlineData("ab{Ctrl+Back}", Refusal.NotEmpty)]                // how much it deleted is not known
    [InlineData("ab{Esc}", Refusal.None)]
    [InlineData("{UpArrow}", Refusal.NotEmpty)]
    [InlineData("{UpArrow}{Esc}", Refusal.None)]
    [InlineData("x{Back}{LeftArrow}", Refusal.NotEmpty)]
    [InlineData("{Tab}", Refusal.NotEmpty)]
    [InlineData("{Ctrl+L}", Refusal.NotEmpty)]                     // enters a character here, unlike on Linux
    [InlineData("{Ctrl+Z}", Refusal.NotEmpty)]
    [InlineData("a{Alt+Esc}", Refusal.NotEmpty)]                   // a key of Windows, not of the client
    [InlineData("é", Refusal.NotEmpty)]
    [InlineData("é{Back}", Refusal.None)]
    [InlineData("{AltGr+Q}", Refusal.NotEmpty)]
    [InlineData("{AltGr+Q}{Back}", Refusal.None)]
    [InlineData("{Alt+130}", Refusal.NotEmpty)]
    [InlineData("{Alt+130}{Esc}", Refusal.None)]
    [InlineData("{Shift}{Ctrl}{Alt}{CapsLock}", Refusal.None)]     // modifiers enter nothing
    [InlineData("{Ctrl+Enter}", Refusal.NotEmpty)]                 // enters a character, does not end the line
    [InlineData("{Enter}", Refusal.Busy)]                          // the answer has not been seen yet
    [InlineData("SELECT 1;{Enter}", Refusal.Busy)]
    public void KeysSinceTheLastEnter(string keys, Refusal expected) => Assert.Equal(expected, After(keys));

    [Theory]
    [InlineData("SELECT 1;{Enter}", Refusal.None)]
    [InlineData("{UpArrow}{Enter}", Refusal.None)]
    [InlineData("SELECT SLEEP(1);{Enter}DROP", Refusal.NotEmpty)]  // typed ahead: it shows up after the next prompt
    [InlineData("SELECT SLEEP(1);{Enter}DROP{Esc}", Refusal.None)]
    public void ANewPromptStartsAnEmptyLine(string keys, Refusal expected) => Assert.Equal(expected, After(keys, newRow: true));

    [Fact]
    public void AHeldKeyCountsAsOftenAsItRepeats()
    {
        var d = Detector();
        d.KeySent(new(true, 3, ConsoleKey.A, 1, 'a', 0));
        d.KeySent(new(true, 2, ConsoleKey.Backspace, 1, '\b', 0));
        Assert.Equal(Refusal.NotEmpty, d.Check(State()));
        d.KeySent(new(true, 1, ConsoleKey.Backspace, 1, '\b', 0));
        Assert.Equal(Refusal.None, d.Check(State()));
    }

    /// <summary>Measured: while a list or a question of the line editor is open, Esc closes only that.</summary>
    [Theory]
    [InlineData("{F7}{Esc}", Refusal.NotEmpty)]
    [InlineData("{F7}{Esc}{Esc}", Refusal.None)]
    [InlineData("a{F9}{Esc}", Refusal.NotEmpty)]
    [InlineData("a{F2}{Esc}{Esc}", Refusal.None)]
    [InlineData("{F9}1{Enter}", Refusal.NotEmpty)]                 // puts line 1 of the history on the input line
    [InlineData("{F9}1{Enter}{Esc}", Refusal.None)]
    [InlineData("{F7}{Enter}", Refusal.Busy)]                      // runs the chosen line
    public void EscMayOnlyCloseAList(string keys, Refusal expected) => Assert.Equal(expected, After(keys));

    [Fact]
    public void CtrlCStartsANewLineOnlyWhereThatIsKnown()
    {
        Assert.Equal(Refusal.Busy, After("abc{Ctrl+C}"));
        Assert.Equal(Refusal.None, After("abc{Ctrl+C}", newRow: true));
        Assert.Equal(Refusal.NotEmpty, After("abc{Ctrl+C}", mariaDb: true, newRow: true));
    }

    [Fact]
    public void SqlThatWasTypedInBlocksTheNextShortcut()
    {
        var d = Detector();
        d.SqlInserted();
        Assert.Equal(Refusal.NotEmpty, d.Check(State()));
        foreach (var key in Keys.Parse("{Esc}"))
            d.KeySent(key);
        Assert.Equal(Refusal.None, d.Check(State()));
    }

    [Fact]
    public void ACustomPromptNeedsItsPattern()
    {
        Assert.Equal(Refusal.UnknownPrompt, Detector().Check(State("toko/uji> ")));
        var d = Detector(patterns: @"\w+/\w+> ");
        Assert.Equal(Refusal.None, d.Check(State("toko/uji> ")));
        Assert.Equal(Refusal.UnknownPrompt, d.Check(State("x toko/uji> ")));
        Assert.Equal(Refusal.None, d.Check(State()));
    }

    [Theory]
    [InlineData(".*")]
    [InlineData("\\s*-> ")]
    [InlineData("(")]
    public void UnsafePromptPatternsAreRejected(string pattern) => Assert.ThrowsAny<ArgumentException>(() => Detector(patterns: pattern));
}
