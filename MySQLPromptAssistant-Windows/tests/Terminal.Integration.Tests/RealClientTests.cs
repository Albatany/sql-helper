using System.Text.RegularExpressions;
using MySQLPromptAssistant.Tests.Shared;
using TestConsole;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>Rule 4: until the shortcut is pressed, the session is plain mysql.exe. And at the end the console is as it was.</summary>
public sealed partial class RealClientSessionTests(DisposableMySql server) : RealClient(server)
{
    [GeneratedRegex(@"\d+(\.\d+)?(?= sec)|(?<=connection id is )\d+")]
    private static partial Regex DiffersEachTime();

    /// <summary>What a terminal is told to do differently: focus, key events, paste, mouse. Not the cursor.</summary>
    private static string[] TerminalModes(ConsoleSession session) => [.. Regex.Matches(session.Output, @"\e\[\?(?!25[hl])[\d;]+[hl]").Select(m => m.Value)];

    /// <param name="start">The first line that is compared.</param>
    private static void AssertSameLook(ConsoleSession plain, ConsoleSession hosted, string start = "Enter password: ")
    {
        Snapshot expected = plain.Look(), actual = hosted.Look();
        // The launcher writes a few lines before the client starts. In the classic window they have scrolled away by now, in both.
        int from = Math.Max(0, Array.FindIndex(expected.Rows, r => r.StartsWith(start))), to = Math.Max(0, Array.FindIndex(actual.Rows, r => r.StartsWith(start)));
        string[] Text(Snapshot s, int first) => [.. s.Rows[first..(s.CursorY + 1)].Select(r => DiffersEachTime().Replace(r, "N"))];
        Assert.Equal(Text(expected, from), Text(actual, to));
        Assert.Equal(expected.Attributes[from..(expected.CursorY + 1)], actual.Attributes[to..(actual.CursorY + 1)]);
        Assert.Equal((expected.CursorX, expected.Title), (actual.CursorX, actual.Title));
    }

    /// <summary>The same text, colors, cursor, title, and exit code, whichever mode is chosen.</summary>
    [Theory]
    [InlineData(Window.KeyEvents, "nlp")]
    [InlineData(Window.PlainText, "gemini model-uji")]
    [InlineData(Window.Classic, "nlp")]
    public void TheClientLooksTheSameAsWithoutTheAssistant(Window window, string mode)
    {
        var hosted = Launch(120, 90, window, mode, environment: new() { ["GEMINI_API_KEY"] = "kunci-palsu" });
        var plain = LaunchPlain(120, 90, window);
        foreach (var session in new[] { plain, hosted })
        {
            Enter(session, "SELECT * FROM pegawai;");
            Enter(session, "SELECT gji FROM pegawai;");
            Enter(session, "SELECT 1", "    -> ");
            Enter(session, "  + 2 AS hasil;");
            Enter(session, "help");
            Enter(session, "USE kosong;");
            Enter(session, "SELECT 'é中' AS x, REPEAT('panjang ', 30) AS lebar;");
            session.Type("setengah{LeftArrow}x{Back}{UpArrow}");
            session.Expect("REPEAT('panjang ', 30) AS lebar;");
            Thread.Sleep(200);
        }
        Assert.Contains(plain.Look().Rows, r => r.StartsWith("Database changed"));
        AssertSameLook(plain, hosted);
        foreach (var session in new[] { plain, hosted })
        {
            session.Type("{Esc}");
            session.ExpectLine(Prompt); // a terminal that sends plain text would make Alt+q of Esc and q at the same moment
            session.Type("quit{Enter}");
            Assert.Equal(0, session.WaitForExit());
            session.Expect("Bye");
        }
        AssertSameLook(plain, hosted);
        Assert.Equal(TerminalModes(plain), TerminalModes(hosted));
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void QuitLeavesTheConsoleAsItWas(Window window)
    {
        var session = Launch(window: window);
        Open(session);
        var family = Family(session);
        Assert.Equal(4, family.Count); // the program, its console, the helper, the client
        session.Type("{Esc}");
        session.ExpectLine(Prompt);
        session.Type("quit{Enter}");
        Assert.Equal(0, session.WaitForExit());
        AssertInOrder(session);
        Assert.All(family, p => Assert.True(p.WaitForExit(5000), $"{p.Id} is still running"));
    }

    private static void AssertInOrder(ConsoleSession session)
    {
        var after = session.Wait(s => (s.InputMode, s.OutputMode) == (session.Before.InputMode, session.Before.OutputMode), "the old modes of the console");
        Assert.Equal(session.Before.Title, after.Title);
        Assert.DoesNotContain(after.Rows, r => r.Contains("~>"));
        if (session.Output != "") // a pseudoconsole: the terminal may only have been told what the console itself tells it at the start
            Assert.DoesNotMatch(@"\e\[\?(1004|9001)l", session.Output);
    }

    [Theory]
    [InlineData("mysql", false, -1)] // the code that Kill gives
    [InlineData("mysql", true, -1)]
    [InlineData("MySQLPromptAssistant", false, null)]
    [InlineData("MySQLPromptAssistant", true, null)]
    public void AKilledProcessTakesTheOthersAlong(string name, bool assistantOpen, int? code)
    {
        var session = Launch();
        if (assistantOpen)
            Open(session);
        var family = Family(session);
        family.First(p => p.ProcessName == name).Kill();
        if (code is not null)
            Assert.Equal(code, session.WaitForExit());
        AssertInOrder(session);
        Assert.All(family, p => Assert.True(p.WaitForExit(5000), $"{p.Id} is still running"));
    }

    /// <summary>Also a client that is just busy: nothing keeps running on the server's side of the window.</summary>
    [Fact]
    public void AClosedWindowEndsEverything()
    {
        var session = Launch();
        session.Type("SELECT SLEEP(60);{Enter}");
        Thread.Sleep(300);
        var family = Family(session);
        session.Dispose();
        Assert.All(family, p => Assert.True(p.WaitForExit(5000), $"{p.Id} is still running"));
    }

    [Theory]
    [InlineData("{Ctrl+C}")]
    [InlineData("{Ctrl+Break}")]
    public void AQueryCanBeStopped(string key)
    {
        var plain = LaunchPlainAfterTheLog();
        var hosted = Launch();
        foreach (var session in new[] { plain, hosted })
        {
            session.Type("SELECT SLEEP(30);{Enter}");
            Thread.Sleep(500);
            session.Type(key);
            session.ExpectLine(Prompt);
            session.Type("abc");
            session.ExpectLine(Prompt + "abc");
            session.Type("{Ctrl+C}");
            session.Wait(s => s.Rows.Contains("mysql> abc^C") && s.Rows[s.CursorY] == "mysql>", "a new prompt");
        }
        // Two threads of mysql.exe write at once when a query is stopped. The lines above this one are mixed up now and then, without this program as well.
        AssertSameLook(plain, hosted, "1 row in set");
        Ask(hosted, "tampilkan semua bagian");
        hosted.ExpectLine("mysql> SELECT * FROM bagian;");
    }

    private ConsoleSession LaunchPlainAfterTheLog()
    {
        StartLog();
        return LaunchPlain();
    }

    [Fact]
    public void AWindowOfAnotherSizeLooksTheSame()
    {
        var plain = LaunchPlainAfterTheLog();
        var hosted = Launch();
        foreach (var session in new[] { plain, hosted })
        {
            Enter(session, "SELECT * FROM pegawai;");
            foreach (var (columns, rows) in new[] { (70, 24), (150, 45), (100, 30) })
            {
                session.Resize(columns, rows);
                session.Wait(s => s.BufferColumns == columns, "the new size");
                Thread.Sleep(400);
                Enter(session, $"SELECT {columns} AS lebar, pegawai.* FROM pegawai;");
            }
        }
        string[] Last(ConsoleSession session) => [.. session.Look() is var s ? s.Rows[(s.CursorY - 11)..(s.CursorY + 1)].Select(r => DiffersEachTime().Replace(r, "N")) : []];
        Assert.Equal(Last(plain), Last(hosted));
        Ask(hosted, "tampilkan semua bagian");
        hosted.ExpectLine("mysql> SELECT * FROM bagian;");
        Thread.Sleep(100); // a key right after Enter would pass for the rest of a paste
        hosted.Type("{Back}{Back}"); // the client's own idea of the cursor still matches the window
        hosted.ExpectLine("mysql> SELECT * FROM bagia");
    }
}

/// <summary>Rules 2 and 3 with the genuine client: the general log of the server tells what has run.</summary>
public sealed class RealClientSqlTests(DisposableMySql server) : RealClient(server)
{
    [Theory]
    [MemberData(nameof(Windows))]
    public void SqlIsTypedButRunsOnlyAfterEnter(Window window)
    {
        var session = Launch(window: window);
        Ask(session, "tampilkan nama pegawai yang gajinya di atas 5 juta");
        session.ExpectLine("mysql> SELECT nama_pegawai FROM pegawai WHERE gaji > 5000000;");
        Thread.Sleep(700);
        Assert.Equal(0, Executed("gaji > 5000000"));
        Assert.DoesNotContain(session.Look().Rows, r => r.Contains("Budi Santoso"));

        session.Type("{Enter}");
        session.Expect("3 rows in set");
        session.Expect("| Budi Santoso ");
        Assert.Equal(1, Executed("gaji > 5000000")); // the same check does notice a real execution
    }

    [Theory]
    [InlineData(Window.KeyEvents, "\n")]
    [InlineData(Window.PlainText, "\n\n\n")]
    [InlineData(Window.PlainText, "\r\ntampilkan semua bagian\r\n")]
    [InlineData(Window.Classic, "\nDROP TABLE pegawai;\n")]
    public void PastedLineBreaksNeverRunTheSql(Window window, string tail)
    {
        const string sql = "mysql> SELECT * FROM pegawai WHERE kode_bagian = 77;";
        var session = Launch(window: window);
        Open(session);
        session.Paste("tampilkan pegawai yang kode bagiannya 77" + tail);
        session.ExpectLine(sql);
        Thread.Sleep(700);
        session.ExpectLine(sql);
        Assert.Equal(0, Executed("kode_bagian = 77"));
        session.Type("{Enter}");
        session.Expect("Empty set");
        Assert.Equal(1, Executed("kode_bagian = 77"));
        Assert.Equal(0, Executed("DROP"));
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void ASecondQuickEnterDoesNotRunTheSql(Window window)
    {
        var session = Launch(window: window);
        Ask(session, "tampilkan pegawai yang kode bagiannya 78");
        session.ExpectLine("mysql> SELECT * FROM pegawai WHERE kode_bagian = 78;");
        session.Type("{Enter}");
        ConsoleSession.SkipIfLate(session.NotYetAt, 250);
        Thread.Sleep(600);
        Assert.Equal(0, Executed("kode_bagian = 78"));
        session.Type("{Enter}");
        session.Expect("Empty set");
    }

    [Fact]
    public void InsertedSqlCanBeEditedAndThenBlocksFollowUps()
    {
        var session = Launch();
        Ask(session, "tampilkan semua data pegawai");
        session.ExpectLine("mysql> SELECT * FROM pegawai;");
        Thread.Sleep(400);
        session.Type("{Back} LIMIT 1;{Enter}");
        session.Expect("1 row in set");
        session.ExpectLine(Prompt);
        Assert.Equal(1, Executed("SELECT * FROM pegawai LIMIT 1"));
        Ask(session, "urutkan berdasarkan gaji tertinggi");
        session.Expect("sudah diubah manual");
    }

    [Fact]
    public void FollowUpsContinueAnUneditedQuery()
    {
        var session = Launch();
        Ask(session, "tampilkan semua data pegawai");
        session.ExpectLine("mysql> SELECT * FROM pegawai;");
        Thread.Sleep(400);
        session.Type("{Enter}");
        session.Expect("5 rows in set");
        session.ExpectLine(Prompt);
        Ask(session, "tambahkan kondisi kode bagian lebih dari 2");
        session.ExpectLine("mysql> SELECT * FROM pegawai WHERE kode_bagian > 2;");
        Thread.Sleep(100); // a key right after Enter would pass for the rest of a paste
        session.Type("{Esc}");
        session.ExpectLine(Prompt);
        Ask(session, "batasi 10 data");
        session.ExpectLine("mysql> SELECT * FROM pegawai WHERE kode_bagian > 2 LIMIT 10;");
        Thread.Sleep(100);
        session.Type("{Ctrl+C}");
        session.ExpectLine(Prompt);
        Ask(session, "batasi 5 data");
        session.ExpectLine("mysql> SELECT * FROM pegawai WHERE kode_bagian > 2 LIMIT 5;");
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void EscLeavesTheInputLineEmpty(Window window)
    {
        var session = Launch(window: window);
        Open(session);
        session.Type("tampilkan pegaw");
        session.ExpectLine("nlp ~> tampilkan pegaw");
        session.Type("{Esc}");
        session.ExpectLine(Prompt);
        Enter(session, "SELECT 'bersih' AS x;");
        session.Expect("| bersih |");
        Assert.Equal(1, Executed("SELECT 'bersih' AS x"));
        Assert.Equal(0, Executed("pegaw "));
    }

    /// <summary>A text of several rows, with characters of one, two, and no cells of their own.</summary>
    [Fact]
    public void LongSqlIsTypedWholeInANarrowWindow()
    {
        var session = Launch(columns: 60);
        var name = "é中😀" + new string('n', 900);
        Open(session);
        session.Paste($"tampilkan nama pegawai, nama bagian, gaji, kota yang nama pegawainya = '{name}' dan gajinya di atas 5 juta\n");
        session.Expect("Enter: ketik SQL ke mysql"); // after a note about the join
        Thread.Sleep(400);
        session.Type("{Enter}");
        session.Wait(s => s.Rows.Any(r => r.StartsWith("mysql> SELECT pegawai.nama_pegawai")) && string.Concat(s.Rows.Select(r => r.PadRight(60))).Contains("AND pegawai.gaji > 5000000;"), "the whole SQL");
        Thread.Sleep(700);
        Assert.Equal(0, Executed("nnnn"));
        session.Type("{Enter}");
        session.Expect("Empty set");
        Assert.Equal(1, Executed($"SELECT pegawai.nama_pegawai, bagian.nama_bagian, pegawai.gaji, pegawai.kota FROM pegawai INNER JOIN bagian ON pegawai.kode_bagian = bagian.kode_bagian WHERE pegawai.nama_pegawai = '{name}' AND pegawai.gaji > 5000000"));
    }

    [Fact]
    public void TheWindowStaysRightOnTheLastRow()
    {
        var session = Launch(rows: 20);
        for (int i = 0; i < 5; i++)
            Enter(session, $"SELECT {i};");
        session.Type("SELECT 99");
        var before = session.ExpectLine("mysql> SELECT 99");
        Assert.Equal(19, before.CursorY);
        session.Type("{Ctrl+G}");
        var shown = session.Expect("Baris input mungkin berisi teks. Tekan Esc, lalu Ctrl+G.");
        Assert.Equal("mysql> SELECT 99", shown.Rows[19]);
        session.Type("{Esc}");
        var after = session.ExpectLine(Prompt);
        Assert.Equal(before.Rows[..19], after.Rows[..19]);
        Ask(session, "tampilkan semua bagian");
        session.ExpectLine("mysql> SELECT * FROM bagian;");
        Thread.Sleep(100); // a key right after Enter would pass for the rest of a paste
        session.Type("{Back}{Back}"); // the client's own idea of the cursor still matches the window
        session.ExpectLine("mysql> SELECT * FROM bagia");
        Assert.Equal(before.Rows[..19], session.Look().Rows[..19]);
    }
}

/// <summary>Rule 3 with the genuine client: only an empty primary prompt will do, and a refusal changes nothing.</summary>
public sealed class RealClientRefusalTests(DisposableMySql server) : RealClient(server)
{
    private const string NotEmpty = "Baris input mungkin berisi teks.", Unfinished = "SQL sebelumnya belum selesai.", Busy = "Klien sedang sibuk atau meminta kata sandi.";

    [Theory]
    [InlineData("SELECT 1", NotEmpty)]
    [InlineData("   ", NotEmpty)]
    [InlineData("   {Home}", NotEmpty)] // the row looks empty, and the cursor stands right behind the prompt
    [InlineData("SELECT 1{Home}", NotEmpty)]
    [InlineData("x{Back}{LeftArrow}", NotEmpty)] // cursor keys: the contents are not known
    [InlineData("SELECT 1{Enter}", Unfinished)] // ->
    [InlineData("SELECT 'a{Enter}", Unfinished)] // '>
    [InlineData("SELECT SLEEP(3);{Enter}", Busy)]
    [InlineData("SELECT 'mysql> ' AS x; SELECT SLEEP(3);{Enter}", Busy)] // a result that looks like a prompt
    public void TheShortcutIsRefusedUnlessThePromptIsClean(string before, string message)
    {
        var session = Launch();
        session.Type(before);
        Thread.Sleep(300);
        var looked = session.Look();
        session.Type("{Ctrl+G}");
        var shown = session.Expect(message);
        Assert.Equal((looked.CursorX, looked.CursorY), (shown.CursorX, shown.CursorY));
        Assert.DoesNotContain(session.Look().Rows, r => r.Contains("~>"));
    }

    [Theory]
    [InlineData("{UpArrow}", 16)]
    [InlineData("{F3}", 16)]
    [InlineData("{F8}", 7)] // the cursor stays in front of the text, right behind the prompt
    public void ARecalledLineIsRefusedAndEscHelps(string key, int cursor)
    {
        var session = Launch();
        Enter(session, "SELECT 5;");
        session.Type(key);
        var recalled = session.Wait(s => s.CursorX == cursor && s.Rows[s.CursorY] == "mysql> SELECT 5;", "the recalled line");
        session.Type("{Ctrl+G}");
        var refused = session.Expect(NotEmpty);
        Assert.Equal((cursor, recalled.CursorY, "mysql> SELECT 5;"), (refused.CursorX, refused.CursorY, refused.Rows[refused.CursorY]));
        session.Type("{Esc}");
        session.ExpectLine(Prompt);
        Ask(session, "tampilkan semua bagian");
        session.ExpectLine("mysql> SELECT * FROM bagian;");
        Assert.Equal(1, Executed("SELECT 5"));
    }

    [Fact]
    public void TheListOfF7IsNotAnEmptyPrompt()
    {
        var session = Launch();
        Enter(session, "SELECT 5;");
        Enter(session, "SELECT 6;");
        session.Type("{F7}");
        session.Expect("0: SELECT 5;");
        session.Type("{Ctrl+G}");
        Thread.Sleep(400);
        Assert.DoesNotContain(session.Look().Rows, r => r.Contains("~>"));
        session.Type("{Esc}");
        session.ExpectLine(Prompt);
        Thread.Sleep(100);
        session.Type("{Esc}");
        Open(session);
        Assert.Equal(1, Executed("SELECT 6"));
    }

    [Fact]
    public void ARefusalKeepsTheTypedLineUsable()
    {
        var session = Launch();
        session.Type("SELECT 11");
        session.ExpectLine("mysql> SELECT 11");
        session.Type("{Ctrl+G}");
        session.Expect(NotEmpty);
        session.Type("+22 AS hasil;");
        var typed = session.ExpectLine("mysql> SELECT 11+22 AS hasil;");
        Assert.DoesNotContain(typed.Rows, r => r.Contains(NotEmpty)); // the message is gone
        session.Type("{Enter}");
        session.Expect("|    33 |");
        Assert.Equal(1, Executed("SELECT 11+22 AS hasil"));
    }

    [Fact]
    public void AnUnfinishedStatementCanBeCancelledAsTheMessageSays()
    {
        var session = Launch();
        Enter(session, "SELECT 1", "    -> ");
        session.Type("{Ctrl+G}");
        session.Expect(@"SQL sebelumnya belum selesai. Ketik \c lalu Enter, lalu Ctrl+G.");
        Enter(session, @"\c");
        Open(session);
    }

    [Fact]
    public void ThePasswordQuestionStaysUsable()
    {
        StartLog();
        var session = Run(Arguments, 120, 40);
        session.ExpectLine("Kata sandi uji untuk membaca skema (Enter jika tidak ada): ");
        session.Type(DisposableMySql.Password + "{Enter}");
        session.ExpectLine("Enter password: ");
        session.Type("{Ctrl+G}");
        session.Expect(Busy);
        session.Type(DisposableMySql.Password + "{Enter}");
        session.ExpectLine(Prompt);
        Assert.DoesNotContain(DisposableMySql.Password, session.Output);
    }

    [Fact]
    public void TextTypedDuringAQueryBlocksTheNextPrompt()
    {
        var session = Launch();
        session.Type("SELECT SLEEP(1);{Enter}");
        Thread.Sleep(300);
        session.Type("DROP");
        session.Expect("1 row in set");
        session.ExpectLine("mysql> DROP");
        session.Type("{Ctrl+G}");
        session.Expect(NotEmpty);
    }

    /// <summary>What runs after \! gets every key, and its prompt is not mistaken for the client's.</summary>
    [Fact]
    public void AProgramOfTheUserGetsTheShortcut()
    {
        var session = Launch();
        session.Type($"\\! \"{ConsoleSession.TestConsole}\" anak{{Enter}}");
        session.Wait(s => s.CursorX == Prompt.Length && s.Rows[s.CursorY] == "mysql>" && s.Rows[s.CursorY - 1].Contains("anak"), "the prompt of the other program");
        Thread.Sleep(300);
        session.Type("{Ctrl+G}x");
        session.ExpectLine("mysql> ^Gx");
        session.Type("{Enter}");
        session.ExpectLine(Prompt);
        Assert.DoesNotContain(session.Look().Rows, r => r.Contains("~>") || r.Contains("Klien sedang"));
        Open(session);
    }

    [Fact]
    public void AShellOfTheUserWorksAsUsual()
    {
        var session = Launch();
        session.Type("\\! cmd /q /k prompt $G{Enter}");
        session.ExpectLine(">");
        session.Type("echo di-cmd{Enter}");
        session.Expect("di-cmd");
        session.Type("{Ctrl+G}");
        session.ExpectLine(">^G");
        session.Type("{Esc}exit{Enter}");
        session.ExpectLine(Prompt);
        Open(session);
    }

    /// <summary>The terminal reports its focus, and a keyboard the end of every key. Neither is text.</summary>
    [Theory]
    [MemberData(nameof(Windows))]
    public void FocusAndKeyReleasesAreHarmless(Window window)
    {
        var session = Launch(window: window);
        if (window != Window.Classic)
            session.Paste("\e[O\e[I");
        session.Type("{Shift}{Ctrl}{Alt}{CapsLock}");
        Thread.Sleep(100);
        Ask(session, "tampilkan semua bagian");
        session.ExpectLine("mysql> SELECT * FROM bagian;");
    }
}

/// <summary>--tls-mode and --tls-ca apply to both connections: the one of the assistant and the one of mysql.exe.</summary>
public sealed class RealClientTlsTests(DisposableMySql server) : RealClient(server)
{
    /// <summary>The server has made its certificates itself. The space in the path is there on purpose.</summary>
    private string Certificate()
    {
        var data = Server.Execute(@"SELECT REPLACE(@@datadir, '\\', '/')").Trim();
        File.Copy(Path.Combine(data, "ca.pem"), Path.Combine(data, "ca saya.pem"), overwrite: true);
        return Path.Combine(data, "ca saya.pem");
    }

    [Theory]
    [InlineData("Required")]
    [InlineData("VerifyCA")]
    [InlineData("Disabled")]
    public void TheModeAppliesToBothConnections(string mode)
    {
        StartLog();
        LogIn(Run([.. Arguments, $"--tls-mode={mode}", .. mode == "VerifyCA" ? (string[])["--tls-ca", Certificate()] : []], 120, 40));
        var used = Server.Execute("SELECT SUBSTRING_INDEX(CONVERT(argument USING utf8mb4), ' using ', -1) FROM mysql.general_log WHERE command_type = 'Connect' AND argument LIKE 'uji@%'");
        Assert.Equal(mode == "Disabled" ? "TCP/IP\nTCP/IP\n" : "SSL/TLS\nSSL/TLS\n", used);
    }

    /// <summary>The certificate is genuine, but not made out to 127.0.0.1.</summary>
    [Fact]
    public void ACertificateForAnotherNameIsRefusedTwice()
    {
        StartLog();
        var session = Run([.. Arguments, "--tls-mode=VerifyFull", "--tls-ca", Certificate()], 120, 40);
        session.ExpectWrapped("Kata sandi uji untuk membaca skema (Enter jika tidak ada): ");
        session.Type(DisposableMySql.Password + "{Enter}");
        session.Expect("Sertifikat TLS server tidak bisa diverifikasi");
        session.ExpectLine("Enter password: ");
        session.Type(DisposableMySql.Password + "{Enter}");
        session.Expect("ERROR 2026 (HY000): SSL connection error");
        Assert.Equal(1, session.WaitForExit());
    }
}

public sealed class RealClientCommandTests(DisposableMySql server) : RealClient(server)
{
    /// <summary>All commands of the assistant, and none of them reaches MySQL.</summary>
    [Fact]
    public void CommandsStayInTheAssistant()
    {
        var session = Launch();
        Open(session);
        foreach (var (command, answer) in new[]
        {
            (":help", ":quit-assistant"), (":schema", "kode_bagian    INT -> bagian.kode_bagian"), (":history", "Belum ada query"), (":explain", "Belum ada query"),
            (":undo", "Tidak ada query sebelumnya"), (":error", "Belum ada galat dari mysql"), (":schema refresh", "Skema perusahaan dimuat: 3 tabel"),
            (":schema tidak_ada", "tidak ada, atau akun"), (":reset", "dilupakan"), (":mode", "Mode sekarang: nlp"), (":model", "Mode nlp tidak memakai model AI"),
            (":apa", "Perintah :apa tidak ada"),
        })
        {
            session.Type(command + "{Enter}");
            session.Expect(answer);
            session.ExpectLine("nlp ~> ");
        }
        session.Type(":quit-assistant{Enter}");
        session.ExpectLine(Prompt);
        Enter(session, "SELECT 1;");
        Assert.Equal(1, Executed("SELECT 1"));
        foreach (var command in new[] { ":help", ":schema", ":history", ":undo", ":mode", ":quit" })
            Assert.Equal(0, Executed(command));
    }

    [Fact]
    public void TheHistoryOfTheAssistant()
    {
        var session = Launch();
        Ask(session, "tampilkan semua bagian");
        session.ExpectLine("mysql> SELECT * FROM bagian;");
        Thread.Sleep(100); // a key right after Enter would pass for the rest of a paste
        session.Type("{Esc}");
        session.ExpectLine(Prompt);
        Ask(session, "tampilkan semua pegawai");
        session.ExpectLine("mysql> SELECT * FROM pegawai;");
        Thread.Sleep(100);
        session.Type("{Esc}");
        session.ExpectLine(Prompt);
        Ask(session, ":history");
        session.Expect("SELECT * FROM bagian;");
        session.ExpectLine("nlp ~> ");
        session.Type(":undo{Enter}");
        session.ExpectLine("mysql> SELECT * FROM bagian;");
    }

    [Fact]
    public void ChangingTheDatabaseInTheClientIsPointedOut()
    {
        var session = Launch();
        Enter(session, "USE kosong;");
        session.Expect("Database changed");
        Open(session);
        session.Expect("Asisten masih memakai skema perusahaan");
    }

    [Theory]
    [InlineData(120)]
    [InlineData(40)]
    public void ErrorsFromTheClientAreExplained(int columns)
    {
        var session = Launch(columns: columns);
        session.Type("SELECT gji FROM pegawai;{Enter}");
        session.Expect("ERROR 1054");
        session.ExpectLine(Prompt);
        session.Type("{Ctrl+G}");
        session.ExpectWrapped("Ketik :error");
        session.ExpectLine("nlp ~> ");
        session.Type(":error{Enter}");
        session.ExpectWrapped("Mungkin maksudnya 'gaji'");
        Assert.Equal(1, Executed("gji"));
    }

    [Fact]
    public void ADatabaseWithANameFromAnotherAlphabet()
    {
        StartLog();
        Server.Execute("CREATE DATABASE IF NOT EXISTS `kafé_中`; CREATE TABLE IF NOT EXISTS `kafé_中`.menu (harga INT); GRANT ALL ON `kafé_中`.* TO 'uji'@'localhost';");
        var session = Run([.. Arguments[..^1], "--db-name=kafé_中"], 120, 40);
        session.ExpectLine("Kata sandi uji untuk membaca skema (Enter jika tidak ada): ");
        session.Type(DisposableMySql.Password + "{Enter}");
        session.Expect("Skema kafé_中");
        LogInToTheClient(session);
        Enter(session, "SELECT DATABASE();");
        session.Expect("| kafé_中 ");
        Ask(session, "tampilkan semua menu");
        session.ExpectLine("mysql> SELECT * FROM menu;");
    }

    [Fact]
    public void TheProgramSpeaksEnglishToo()
    {
        StartLog();
        var session = Run(Arguments, 120, 40, config: """{ "language": "en" }""");
        session.ExpectLine("Password of uji for reading the schema (Enter if there is none): ");
        session.Type(DisposableMySql.Password + "{Enter}");
        session.Expect("Schema perusahaan: ");
        LogInToTheClient(session);
        session.Type("x{Ctrl+G}");
        session.Expect("The input line may contain text. Press Esc, then Ctrl+G.");
        session.Type("{Esc}");
        session.ExpectLine(Prompt);
        Ask(session, ":help");
        session.Expect("show all modes");
        session.ExpectLine("nlp ~> ");
        session.Type("tampilkan pegawai yang belum menikah{Enter}"); // from here on it answers in the language of the request
        session.ExpectLine("nlp ~> ");
        session.Type(":history{Enter}");
        session.Expect("Belum ada query.");
    }
}
