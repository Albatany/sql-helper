using System.Diagnostics;
using MySQLPromptAssistant.WindowsTerminal.TerminalInput;
using TestConsole;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>
/// The terminal host in a real console, with a real pseudoconsole and the real helper inside. The client and the assistant are stand-ins:
/// every line that the client receives is logged, so a test can tell what would have run.
/// </summary>
public abstract class HostTestBase(string clientName = "mysql", string prompt = "mysql> ") : IDisposable
{
    private readonly List<ConsoleSession> _sessions = [];
    private protected FakeClient Client { get; } = new(clientName, prompt);

    public static TheoryData<Window> Windows => new(Window.KeyEvents, Window.PlainText, Window.Classic);

    public void Dispose()
    {
        _sessions.ForEach(s => s.Dispose());
        Client.Dispose();
        GC.SuppressFinalize(this);
    }

    private protected ConsoleSession Start(int columns = 80, int rows = 25, Window window = Window.KeyEvents, params string[] options)
    {
        var session = new ConsoleSession([ConsoleSession.TestConsole, "host", .. options, "--", Client.Program, "--user=x"], columns, rows, window);
        _sessions.Add(session);
        session.ExpectLine(prompt);
        Client.WaitUntilItReads();
        return session;
    }

    private protected ConsoleSession StartPlain(int columns = 80, int rows = 25, Window window = Window.KeyEvents)
    {
        var session = new ConsoleSession([Client.Program, "--user=x"], columns, rows, window);
        _sessions.Add(session);
        session.ExpectLine(prompt);
        return session;
    }

    private protected void Open(ConsoleSession session)
    {
        Client.WaitUntilItReads();
        session.Type("{Ctrl+G}");
        session.ExpectLine("uji ~> ");
    }

    /// <summary>Gives the client a line and waits for the prompt that follows.</summary>
    private protected void Enter(ConsoleSession session, string line)
    {
        int row = session.Look().CursorY;
        session.Type(line + "{Enter}");
        session.Wait(s => s.CursorY > row && s.CursorX == prompt.Length && s.Rows[s.CursorY] == prompt.TrimEnd(), $"the prompt after '{line}'");
        Client.WaitUntilItReads();
    }

    /// <summary>The rows without the one that names the process, which differs between two runs.</summary>
    private protected static string[] Rows(Snapshot s) => [.. s.Rows.Select(r => r.StartsWith("pid:") ? "pid" : r)];
}

public class HostPassThroughTests : HostTestBase
{
    /// <summary>Rule 4: until the shortcut is pressed, nothing tells the session from the client alone.</summary>
    [Theory]
    [InlineData(Window.KeyEvents, 80)]
    [InlineData(Window.PlainText, 80)]
    [InlineData(Window.KeyEvents, 34)]
    [InlineData(Window.Classic, 120)]
    public void TheSessionLooksLikeTheClientAlone(Window window, int columns)
    {
        var plain = StartPlain(columns, 12, window);
        var hosted = Start(columns, 12, window);
        foreach (var session in new[] { plain, hosted })
        {
            session.Type("SELECT 'é' FROM sesuatu yang panjang;{Enter}galat{Enter}abc{LeftArrow}x{Back}{UpArrow}{Esc}SELECT 'tulisan yang lewat tepi jendela sekali atau dua kali saja';");
            session.Wait(s => s.Rows.Any(r => r.Contains("saja';") || r.EndsWith("';")), "the last line");
            Thread.Sleep(200);
        }
        Snapshot expected = plain.Look(), actual = hosted.Look();
        Assert.Equal(Rows(expected), Rows(actual));
        Assert.Equal((expected.CursorX, expected.CursorY, expected.Title), (actual.CursorX, actual.CursorY, actual.Title));
        Assert.Equal(expected.Attributes, actual.Attributes);
        Assert.DoesNotContain("\e[?1049h", hosted.Output);
    }

    [Theory]
    [InlineData(Window.KeyEvents)]
    [InlineData(Window.Classic)]
    public void TheExitCodeAndTheConsoleModesComeBack(Window window)
    {
        int columns = window == Window.Classic ? 120 : 80;
        var plain = StartPlain(columns, window: window);
        var hosted = Start(columns, window: window);
        Assert.NotEqual((hosted.Before.InputMode, hosted.Before.OutputMode), (hosted.Look().InputMode, hosted.Look().OutputMode));
        foreach (var session in new[] { plain, hosted })
        {
            session.Type("quit{Enter}");
            Assert.Equal(5, session.WaitForExit());
        }
        Snapshot expected = plain.Look(), actual = hosted.Look();
        Assert.Equal((hosted.Before.InputMode, hosted.Before.OutputMode, hosted.Before.Title), (actual.InputMode, actual.OutputMode, actual.Title));
        Assert.Equal(Rows(expected), Rows(actual));
        Assert.Equal((expected.CursorX, expected.CursorY), (actual.CursorX, actual.CursorY));
    }

    [Fact]
    public void AClientThatCannotStartIsNamed()
    {
        using var session = new ConsoleSession([ConsoleSession.TestConsole, "host", "--", @"C:\tidak ada\mysql.exe"]);
        Assert.Equal(127, session.WaitForExit());
        Assert.Contains(session.Look().Rows, r => r.StartsWith(@"C:\tidak ada\mysql.exe: tidak bisa dijalankan: "));
    }

    [Fact]
    public void ANewWindowSizeReachesTheClient()
    {
        var session = Start();
        session.Resize(100, 30);
        session.Wait(s => s.BufferColumns == 100, "the new size");
        Thread.Sleep(400);
        session.Type("layar{Enter}");
        session.Expect("layar: 100x30");
    }

    [Fact]
    public void AltGrAndCodesOnTheKeypadReachTheClient()
    {
        var session = Start();
        session.Type("{AltGr+Q}{Alt+130}中😀{Enter}");
        session.Expect("diterima");
        Assert.Equal(["@é中😀"], Client.Received);
    }

    [Fact]
    public void CtrlCAndCtrlBreakReachTheClient()
    {
        var session = Start();
        session.Type("abc");
        session.ExpectLine("mysql> abc"); // the echo: the client reads
        session.Type("{Ctrl+C}");
        session.Expect("^C");
        session.ExpectLine("mysql> ");
        session.Type("tidur{Enter}");
        session.ExpectLine("");
        session.Type("{Ctrl+Break}");
        session.Expect("^Break");
        Client.GoOn();
        session.ExpectLine("mysql> ");
        session.Type("lanjut{Enter}");
        session.Expect("diterima");
        Assert.Equal(["tidur", "lanjut"], Client.Received);
    }

    /// <summary>A program that was started in the background passes on that Ctrl+C is ignored. A long query must be stoppable all the same.</summary>
    [Fact]
    public void CtrlCWorksUnderAShellThatIgnoresIt()
    {
        using var session = new ConsoleSession([ConsoleSession.TestConsole, "host", "--", Client.Program, "--user=x"], ignoreCtrlC: true);
        session.ExpectLine("mysql> ");
        session.Type("abc");
        session.ExpectLine("mysql> abc"); // the echo: the client reads
        session.Type("{Ctrl+C}");
        session.Expect("^C");
        session.ExpectLine("mysql> ");
    }

}

/// <summary>Nothing but the user's own Enter runs the SQL.</summary>
public class HostEnterTests : HostTestBase
{
    /// <summary>Rules 2 and 3: the SQL stands on the input line, and only the user's Enter runs it.</summary>
    [Theory]
    [MemberData(nameof(Windows))]
    public void SqlIsTypedAndWaitsForEnter(Window window)
    {
        var session = Start(120, 30, window);
        Open(session);
        session.Type("sql{Enter}");
        session.ExpectLine("mysql> SELECT 1 ;");
        Thread.Sleep(800);
        Assert.Empty(Client.Received);
        session.Type("{Enter}");
        session.Expect("diterima");
        Assert.Equal(["SELECT 1 ;"], Client.Received);
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void AnImpatientSecondEnterDoesNotRunTheSql(Window window)
    {
        var session = Start(120, 30, window);
        Open(session);
        long start = Environment.TickCount64;
        session.Type("sql{Enter}{Enter}");
        Thread.Sleep(120);
        session.Type("{Enter}");
        ConsoleSession.SkipIfLate(start, 250);
        session.ExpectLine("mysql> SELECT 1 ;");
        Thread.Sleep(700);
        Assert.Empty(Client.Received);
        session.Type("{Enter}");
        session.Expect("diterima");
        Assert.Equal(["SELECT 1 ;"], Client.Received);
    }

    /// <summary>On a busy computer the client can show the SQL late. Until then nobody can know what Enter would run.</summary>
    [Fact]
    public void EnterMeansNothingUntilTheSqlCanBeSeen()
    {
        var session = Start();
        Enter(session, "telat");
        Open(session);
        Client.GoOn(); // from now on it does not read
        session.Type("sql{Enter}");
        session.ExpectLine("mysql> ");
        Thread.Sleep(500);
        session.Type("{Enter}");
        Thread.Sleep(200);
        Client.GoOn(); // now it does
        session.ExpectLine("mysql> SELECT 1 ;");
        Thread.Sleep(500);
        Assert.Equal(["telat"], Client.Received);
        session.Type("{Enter}");
        session.Expect("diterima");
        Assert.Equal(["telat", "SELECT 1 ;"], Client.Received);
    }

    [Theory]
    [InlineData(Window.KeyEvents)]
    [InlineData(Window.Classic)]
    public void AHeldEnterDoesNotRunTheSql(Window window)
    {
        KeyEvent press = new(true, 1, ConsoleKey.Enter, 28, '\r', 0), release = press with { Down = false };
        var session = Start(120, 30, window);
        Open(session);
        session.Type("sql");
        session.Send(press);
        session.ExpectLine("mysql> SELECT 1 ;");
        for (int i = 0; i < 12; i++) // a keyboard repeats after about 500 ms, longer than the usual pause after typing
        {
            Thread.Sleep(i == 0 ? 500 : 60);
            session.Send(press);
        }
        Thread.Sleep(200);
        Assert.Empty(Client.Received);
        session.Send(release);
        Thread.Sleep(400);
        Assert.Empty(Client.Received);
        session.Send(press, release);
        session.Expect("diterima");
        Assert.Equal(["SELECT 1 ;"], Client.Received);
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void TheRestOfAPasteIsDropped(Window window)
    {
        var session = Start(120, 30, window);
        Open(session);
        session.Paste("sql\nDROP TABLE pegawai;\nquit\n");
        session.ExpectLine("mysql> SELECT 1 ;");
        Thread.Sleep(700);
        session.ExpectLine("mysql> SELECT 1 ;");
        Assert.Empty(Client.Received);
    }

    [Fact]
    public void AfterAWaitEnterIsIgnoredLonger()
    {
        var session = Start();
        Open(session);
        session.Type("lambat 600{Enter}");
        session.ExpectLine("mysql> SELECT 2;");
        Thread.Sleep(600);
        session.Type("{Enter}");
        ConsoleSession.SkipIfLate(session.NotYetAt, 900);
        Thread.Sleep(400);
        Assert.Empty(Client.Received);
        Thread.Sleep(300);
        session.Type("{Enter}");
        session.Expect("diterima");
        Assert.Equal(["SELECT 2;"], Client.Received);
    }
}

public class HostTypedSqlTests : HostTestBase
{
    /// <summary>The note would vanish with the second screen, so the user reads it first.</summary>
    [Fact]
    public void AnAnswerWithANoteWaitsForEnter()
    {
        var session = Start();
        Open(session);
        session.Type("catatan{Enter}{Enter}"); // the second one comes too soon to be an answer
        session.Expect("Catatan: hanya contoh");
        session.Expect("Enter: ketik SQL ke mysql");
        Thread.Sleep(500);
        session.Type("{Esc}");
        session.ExpectLine("uji ~> ");
        session.Type("catatan{Enter}");
        session.Expect("Enter: ketik SQL ke mysql");
        Thread.Sleep(400);
        session.Type("{Enter}");
        session.ExpectLine("mysql> SELECT 1;");
        Thread.Sleep(500);
        Assert.Empty(Client.Received);
    }

    [Fact]
    public void SqlWithControlCharactersIsNotTyped()
    {
        var session = Start();
        Open(session);
        session.Type("kendali{Enter}");
        Thread.Sleep(500);
        session.Type("{Esc}");
        session.ExpectLine("mysql> ");
        Assert.Empty(Client.Received);
    }

    [Fact]
    public void SqlOfAnyScriptAndLengthIsTypedWhole()
    {
        var session = Start(50, 20);
        Open(session);
        session.Type("aksara{Enter}");
        session.Wait(s => s.Rows[s.CursorY].StartsWith("mysql> SELECT 'é中"), "the SQL");
        Thread.Sleep(400);
        session.Type("{Enter}");
        session.Expect("diterima");
        Open(session);
        session.Type("panjang{Enter}");
        session.Expect("m_60;"); // the rest stands on the row before
        Thread.Sleep(400);
        session.Type("{Enter}");
        session.ExpectLine("mysql> ");
        Assert.Equal(["SELECT 'é中😀';", ScriptedSql()], Client.Received);
    }

    private static string ScriptedSql() => "SELECT " + string.Join(", ", Enumerable.Range(1, 60).Select(i => $"{i} AS kolom_{i}")) + ";";

    /// <summary>The assistant must not go on from a query that the user has changed.</summary>
    [Theory]
    [InlineData("x{Back}{Enter}", 1)]
    [InlineData("{LeftArrow}{Enter}", 1)]
    [InlineData("{Enter}", 0)]
    [InlineData("{Shift}{Enter}", 0)]
    [InlineData("{Esc}halo{Enter}", 0)]
    [InlineData("{Ctrl+C} halo{Enter}", 0)]
    public void EditingTheTypedSqlIsReported(string keys, int edited)
    {
        var session = Start();
        Open(session);
        session.Type("sql{Enter}");
        session.ExpectLine("mysql> SELECT 1 ;");
        Thread.Sleep(400);
        foreach (var part in keys.Split(' ')) // Ctrl+C is a signal, and keys in the same millisecond can overtake it
        {
            session.Type(part);
            Thread.Sleep(100);
        }
        session.Expect("diterima");
        session.ExpectLine("mysql> ");
        session.Type("{Ctrl+G}");
        Assert.Equal($"diubah: {edited}", session.ExpectLine("uji ~> ").Rows.Last(r => r.StartsWith("diubah"))); // the first one is from before
    }

    [Fact]
    public void ANewWindowSizeWhileTheAssistantIsOpen()
    {
        var session = Start(80, 25);
        Open(session);
        session.Resize(60, 15);
        session.Wait(s => s.BufferColumns == 60, "the new size");
        Thread.Sleep(300);
        session.Type("sql{Enter}");
        session.ExpectLine("mysql> SELECT 1 ;");
        Thread.Sleep(400);
        session.Type("{Enter}layar{Enter}");
        session.Expect("layar: 60x15");
        Assert.Equal(["SELECT 1 ;", "layar"], Client.Received);
    }
}

public class HostConversationTests : HostTestBase
{
    [Theory]
    [MemberData(nameof(Windows))]
    public void TheShortcutOpensTheAssistantAndEscGoesBack(Window window)
    {
        var session = Start(120, 30, window);
        var before = session.Look();
        Open(session);
        session.Type("tampilkan{Esc}");
        var after = session.ExpectLine("mysql> ");
        Assert.Equal(before.Rows, after.Rows);
        Assert.Equal((before.CursorX, before.CursorY), (after.CursorX, after.CursorY));
        session.Type("halo{Enter}");
        session.Expect("diterima");
        Assert.Equal(["halo"], Client.Received); // neither the shortcut nor the request has reached the client
    }

    [Fact]
    public void AnswersWithoutSqlStayInTheAssistant()
    {
        var session = Start();
        Open(session);
        session.Type("apa saja{Enter}");
        session.Expect("jawaban: apa saja");
        session.ExpectLine("uji ~> ");
        session.Type("{Enter}satu lagi{Enter}");
        session.Expect("jawaban: satu lagi");
        session.Type("tutup{Enter}");
        session.ExpectLine("mysql> ");
        Open(session);
        session.Expect("jawaban: apa saja"); // the conversation is still there
        Assert.Empty(Client.Received);
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void TheInputLineOfTheAssistant(Window window)
    {
        var session = Start(120, 30, window);
        Open(session);
        session.Type("salah{Ctrl+U}kode é中{LeftArrow}😀x{Back}😀{Back}!");
        session.Wait(s => s.Rows[s.CursorY] == "uji ~> kode é中\uFFFD!", "the edited line");
        session.Type("{Enter}");
        session.Expect("0020 00E9 4E2D D83D DE00 0021");
        session.Paste("hitung " + string.Concat(Enumerable.Repeat("0123456789", 180)) + "\n");
        session.Expect("jumlah: 1800");
        Assert.Empty(Client.Received);
    }

    [Theory]
    [InlineData("{Ctrl+C}")]
    [InlineData("{Ctrl+G}")]
    [InlineData("{Esc}")]
    public void SeveralKeysGoBack(string key)
    {
        var session = Start();
        Open(session);
        session.Type("setengah" + key);
        session.ExpectLine("mysql> ");
        session.Type("lanjut{Enter}");
        session.Expect("diterima");
        Assert.Equal(["lanjut"], Client.Received);
    }

    [Fact]
    public void AHeldShortcutOpensTheAssistantOnce()
    {
        var session = Start();
        KeyEvent ctrl = new(true, 1, KeyEvent.CtrlKey, 29, '\0', 8), press = new(true, 1, ConsoleKey.G, 34, '\a', 8);
        session.Send(ctrl, press);
        session.ExpectLine("uji ~> ");
        for (int i = 0; i < 5; i++)
        {
            Thread.Sleep(40);
            session.Send(press);
        }
        Thread.Sleep(200);
        session.ExpectLine("uji ~> ");
        session.Send(press with { Down = false }, ctrl with { Down = false, State = 0 });
        Thread.Sleep(100);
        session.Type("{Ctrl+G}");
        session.ExpectLine("mysql> ");
    }

    [Fact]
    public void WaitingShowsTheTimeAndCanBeCancelled()
    {
        var session = Start();
        Open(session);
        var asked = Stopwatch.StartNew();
        session.Type("lambat 20000{Enter}");
        session.ExpectWaiting(0, asked);
        session.Type("diabaikan{Enter}");
        session.ExpectWaiting(1, asked);
        session.Type("{Esc}");
        session.Expect("batal");
        session.ExpectLine("uji ~> ");
        Assert.DoesNotContain(session.Look().Rows, r => r.Contains("diabaikan"));
        session.Type("{Esc}"); // the same key again goes back
        session.ExpectLine("mysql> ");
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void ASecretIsNeverShown(Window window)
    {
        var session = Start(120, 30, window);
        Open(session);
        session.Type("rahasia{Enter}");
        session.ExpectLine("Kunci: ");
        session.Type("sk-Sangat");
        session.ExpectLine("Kunci: *********");
        session.Paste("Rahasia");
        session.ExpectLine("Kunci: ****************");
        session.Type("{Enter}");
        session.Expect("panjang kunci: 16");
        session.ExpectLine("uji ~> ");
        session.Type("{UpArrow}{PageUp}{Esc}");
        session.ExpectLine("mysql> ");
        session.Type("{UpArrow}{F7}"); // the history of the console
        Thread.Sleep(200);
        foreach (var text in new[] { session.Output, string.Join('\n', session.Look().Rows) })
            Assert.DoesNotContain("angat", text);
    }

    [Fact]
    public void TheLastErrorOfTheClientIsPassedOnWhole()
    {
        var session = Start(30, 25);
        session.Type("galat{Enter}");
        session.Expect("field list'");
        session.ExpectLine("mysql> ");
        session.Resize(26, 20);
        Thread.Sleep(500);
        session.Resize(90, 25);
        Thread.Sleep(500);
        Open(session);
        Assert.Single(session.Look().Rows, r => r.Contains("terlihat"));
        session.Expect("terlihat: ERROR 1054 (42S22): Unknown column 'nma' in 'field list'");
    }

    [Fact]
    public void AnErrorFromBeforeAResizeIsNewWhenItComesAgain()
    {
        var session = Start(80, 25);
        session.Type("galat{Enter}halo{Enter}halo{Enter}halo{Enter}halo{Enter}");
        session.Wait(s => s.Rows.Count(r => r == "diterima") == 4 && s.Rows[s.CursorY] == "mysql>", "the last prompt");
        session.Resize(80, 8); // the error is not painted again
        Thread.Sleep(500);
        session.Type("galat{Enter}");
        session.Expect("ERROR 1054");
        session.ExpectLine("mysql> ");
        session.Type("{Ctrl+G}");
        Assert.Equal(2, session.ExpectLine("uji ~> ").Rows.Count(r => r.StartsWith("terlihat: ERROR 1054")));
    }

    [Fact]
    public void LongAnswersCanBeScrolled()
    {
        var session = Start(80, 10);
        Open(session);
        session.Type("banyak{Enter}");
        session.Expect("baris 60");
        Assert.DoesNotContain("baris 51", session.Look().Rows);
        session.Type("{PageUp}");
        session.Wait(s => s.Rows.Contains("baris 51") && !s.Rows.Contains("baris 60"), "the page before");
        session.Type("{UpArrow}{UpArrow}");
        session.Wait(s => s.Rows.Contains("baris 42"), "two rows more");
        session.Type("a");
        session.Expect("baris 60");
        session.ExpectLine("uji ~> a");
    }

    [Fact]
    public void TheEndOfTheClientClosesTheAssistant()
    {
        var session = Start();
        Enter(session, "nanti-keluar");
        Open(session);
        Client.GoOn();
        Assert.Equal(7, session.WaitForExit());
        var after = session.Look();
        Assert.Contains(after.Rows, r => r.Contains("selesai"));
        Assert.DoesNotContain(after.Rows, r => r.Contains("uji ~>"));
        Assert.Equal((session.Before.InputMode, session.Before.OutputMode), (after.InputMode, after.OutputMode));
    }
}

/// <summary>Whatever ends suddenly: the user's console is in order again, and nothing keeps running.</summary>
public class HostSuddenEndTests : HostTestBase
{
    private (ConsoleSession Session, Process Host, Process Helper, Process Client) StartAll(bool assistantOpen, Window window = Window.KeyEvents)
    {
        var session = Start(window == Window.Classic ? 120 : 80, window: window);
        session.Type("siapa{Enter}");
        var row = session.Expect("proses: ").Rows.Single(r => r.StartsWith("proses: ")).Split(' ');
        session.ExpectLine("mysql> ");
        if (assistantOpen)
            Open(session);
        var host = Process.GetProcessById(session.Look().Processes.Except(session.Before.Processes).Single());
        var helper = Process.GetProcessById(int.Parse(row[2]));
        _ = helper.SafeHandle; // without an open handle its exit code is lost
        return (session, host, helper, Process.GetProcessById(int.Parse(row[1])));
    }

    private static void ConsoleIsInOrder(ConsoleSession session)
    {
        var after = session.Wait(s => (s.InputMode, s.OutputMode) == (session.Before.InputMode, session.Before.OutputMode), "the old modes of the console");
        Assert.Contains("mysql> siapa", after.Rows); // the main screen
        Assert.DoesNotContain(after.Rows, r => r.Contains("uji ~>"));
    }

    private static void CursorIsBehindThePrompt(ConsoleSession session)
    {
        var after = session.Look();
        Assert.Equal(("mysql>", 7), (after.Rows[after.CursorY], after.CursorX));
    }

    [Theory]
    [InlineData(Window.KeyEvents, false)]
    [InlineData(Window.KeyEvents, true)]
    [InlineData(Window.Classic, true)]
    public void KilledHost(Window window, bool assistantOpen)
    {
        var (session, host, helper, client) = StartAll(assistantOpen, window);
        host.Kill();
        ConsoleIsInOrder(session);
        CursorIsBehindThePrompt(session); // the shell goes on from there
        Assert.True(helper.WaitForExit(5000) && client.WaitForExit(5000));
        Assert.NotEqual(0xC0000409, (uint)helper.ExitCode); // a crash: Windows writes a report about it and holds the process for up to 5 seconds
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KilledHelper(bool assistantOpen)
    {
        var (session, _, helper, client) = StartAll(assistantOpen);
        helper.Kill();
        Assert.Equal(1, session.WaitForExit());
        ConsoleIsInOrder(session);
        session.Expect("Proses terminal pembantu berhenti tiba-tiba.");
        Assert.True(client.WaitForExit(5000));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KilledClient(bool assistantOpen)
    {
        var (session, _, helper, client) = StartAll(assistantOpen);
        client.Kill();
        Assert.Equal(-1, session.WaitForExit()); // the code that Kill gives
        ConsoleIsInOrder(session);
        Assert.True(helper.WaitForExit(5000));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosedWindow(bool assistantOpen)
    {
        var (session, host, helper, client) = StartAll(assistantOpen);
        session.Dispose();
        Assert.True(host.WaitForExit(5000) && helper.WaitForExit(5000) && client.WaitForExit(5000));
    }
}

public class HostRefusalTests : HostTestBase
{
    private void Refused(ConsoleSession session, string message)
    {
        var before = session.Look();
        session.Type("{Ctrl+G}");
        var shown = session.Expect(message);
        Assert.Equal((before.CursorX, before.CursorY), (shown.CursorX, shown.CursorY));
        Assert.DoesNotContain("\e[?1049h", session.Output);
        session.Type("{Shift}");
        Thread.Sleep(100);
        session.Expect(message); // a modifier alone is not the next key
    }

    [Fact]
    public void TextOnTheInputLine()
    {
        var session = Start();
        session.Type("abc");
        session.ExpectLine("mysql> abc");
        var before = session.Look();
        Refused(session, "Baris input mungkin berisi teks. Tekan Esc, lalu Ctrl+G.");
        session.Type("d");
        var after = session.ExpectLine("mysql> abcd");
        before.Rows[before.CursorY] += "d";
        Assert.Equal(before.Rows, after.Rows); // the message is gone without a trace
        Assert.Equal(before.Attributes, after.Attributes);
        session.Type("{Esc}");
        session.ExpectLine("mysql> ");
        Open(session);
        Assert.Empty(Client.Received);
    }

    [Fact]
    public void OutputRemovesTheMessage()
    {
        var session = Start();
        Enter(session, "nanti");
        session.Type("abc{Ctrl+G}");
        session.Expect("Baris input mungkin berisi teks.");
        Client.GoOn();
        var after = session.Expect("tiba-tiba");
        Assert.DoesNotContain(after.Rows, r => r.Contains("Baris input"));
    }

    [Theory]
    [InlineData(100, 30)]
    [InlineData(70, 20)]
    public void ANewWindowSizeRemovesTheMessage(int columns, int rows)
    {
        var session = Start();
        Enter(session, "satu");
        session.Type("abc{Ctrl+G}");
        session.Expect("Baris input mungkin berisi teks.");
        session.Resize(columns, rows);
        var after = session.Wait(s => s.BufferColumns == columns && !s.Rows.Any(r => r.Contains("Baris input")), "the window without the message");
        Assert.Equal("mysql> abc", after.Rows[after.CursorY]);
        Assert.Contains("diterima", after.Rows);
    }

    [Fact]
    public void InvisibleTextOnTheInputLine()
    {
        var session = Start();
        session.Type("  {Home}");
        Thread.Sleep(200);
        session.ExpectLine("mysql> ");
        Refused(session, "Baris input mungkin berisi teks.");
    }

    [Fact]
    public void AnUnfinishedStatement()
    {
        var session = Start();
        session.Type("belum{Enter}");
        session.ExpectLine("    -> ");
        Refused(session, @"SQL sebelumnya belum selesai. Ketik \c lalu Enter, lalu Ctrl+G.");
    }

    [Fact]
    public void AClientThatIsBusy()
    {
        var session = Start();
        session.Type("spoof{Enter}");
        session.Wait(s => s.CursorX == 7 && s.CursorY == 3, "the false prompt");
        Refused(session, "Klien sedang sibuk atau meminta kata sandi. Tunggu prompt muncul.");
    }

    [Fact]
    public void APasswordQuestion()
    {
        var session = Start();
        session.Type("sandi{Enter}");
        session.ExpectLine("Enter password: ");
        Refused(session, "Klien sedang sibuk atau meminta kata sandi.");
    }

    [Fact]
    public void OnTheLastRowTheMessageStandsAbove()
    {
        var session = Start(80, 6);
        session.Type("satu{Enter}dua{Enter}tiga{Enter}abc");
        session.ExpectLine("mysql> abc");
        Thread.Sleep(100);
        var before = session.Look();
        Assert.Equal(5, before.CursorY);
        Refused(session, "Baris input mungkin berisi teks.");
        Assert.Contains("Baris input", session.Look().Rows[4]);
        session.Type("d");
        var after = session.ExpectLine("mysql> abcd");
        before.Rows[5] += "d";
        Assert.Equal(before.Rows, after.Rows);
        Assert.Equal(before.Attributes, after.Attributes);
    }

    /// <summary>What runs after \! gets every key, even if its prompt looks like the client's.</summary>
    [Fact]
    public void AnotherProgramInTheConsole()
    {
        var session = Start();
        session.Type("anak{Enter}");
        session.Wait(s => s.CursorY == 3 && s.CursorX == 7, "the prompt of the other program");
        Thread.Sleep(300);
        session.Type("{Ctrl+G}x");
        session.Wait(s => s.Rows[3] is "mysql> ^Gx", "the key in the other program");
        Assert.DoesNotContain("\e[?1049h", session.Output);
        Assert.DoesNotContain(session.Look().Rows, r => r.Contains("Klien") || r.Contains("Prompt"));
        session.Type("{Enter}");
        session.Wait(s => s.CursorY == 4 && s.CursorX == 7, "the prompt of the client");
        Open(session);
    }

    /// <summary>The prompt is checked again right before the SQL is typed. A new empty prompt is a change too: something happened that the user has not seen.</summary>
    [Theory]
    [InlineData("nanti")]
    [InlineData("nanti-prompt")]
    public void AClientThatChangedMeanwhile(string command)
    {
        var session = Start();
        Enter(session, command);
        Open(session);
        Client.GoOn();
        session.Type("sql{Enter}");
        session.Expect("Klien berubah selama asisten terbuka, jadi SQL tidak disisipkan.");
        session.Expect("SELECT 1 ;");
        Thread.Sleep(100); // a key right after Enter would pass for the rest of a paste
        session.Type("{Esc}");
        session.Expect("tiba-tiba");
        Assert.DoesNotContain(session.Look().Rows, r => r.Contains("SELECT"));
        Assert.Equal([command], Client.Received);
    }
}

public class HostCustomPromptTests() : HostTestBase(prompt: "toko/uji> ")
{
    [Fact]
    public void AnUnknownPromptIsRefused()
    {
        var session = Start();
        session.Type("{Ctrl+G}");
        session.Expect("Prompt ini tidak dikenali. Lihat --prompt-pattern di panduan.");
    }

    [Fact]
    public void APatternAndAnotherShortcut()
    {
        var session = Start(options: ["--pola", @"\w+/\w+> ", "--tombol", "T"]);
        session.Type("{Ctrl+T}");
        session.ExpectLine("uji ~> ");
        session.Type("sql{Enter}");
        session.ExpectLine("toko/uji> SELECT 1 ;");
        Assert.Empty(Client.Received);
    }
}

/// <summary>NOT a test of a real MariaDB client: a stand-in that leaves the input mode alone and quits on Ctrl+C, as that one does.</summary>
public class HostMariaDbTests() : HostTestBase("mariadb", "MariaDB [toko]> ")
{
    [Fact]
    public void SqlIsTypedAndWaitsForEnter()
    {
        var session = Start(options: "--mariadb");
        Open(session);
        session.Type("sql{Enter}");
        session.ExpectLine("MariaDB [toko]> SELECT 1 ;");
        Thread.Sleep(500);
        Assert.Empty(Client.Received);
        session.Type("{Enter}");
        session.Expect("diterima");
        Assert.Equal(["SELECT 1 ;"], Client.Received);
    }

    /// <summary>Its input mode says nothing, so the look of the row has to.</summary>
    [Fact]
    public void AnEmptyRowWhileAQueryRunsIsBusy()
    {
        var session = Start(options: "--mariadb");
        session.Type("tidur{Enter}");
        session.ExpectLine("");
        session.Type("{Ctrl+G}");
        session.Expect("Klien sedang sibuk");
    }

    [Fact]
    public void CtrlCEndsThisClient()
    {
        var session = Start(options: "--mariadb");
        session.Type("abc");
        session.ExpectLine("MariaDB [toko]> abc"); // the echo: the client reads
        session.Type("{Ctrl+C}");
        Assert.Equal(1, session.WaitForExit());
    }
}
