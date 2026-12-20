using System.Diagnostics;
using System.Text.RegularExpressions;
using MySQLPromptAssistant.Tests.Shared;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>The complete application with the genuine mysql client and a private server. Skipped when MySQL is not installed.</summary>
public sealed class RealClientTests(DisposableMySql server) : IClassFixture<DisposableMySql>
{
    private const string CtrlG = "\a", CtrlC = "\x03", CtrlD = "\x04", Escape = "\e", Enter = "\r";

    private void RequireServer() => Assert.SkipWhen(server.SkipReason is not null, server.SkipReason ?? "");

    private string[] Arguments => ["launch", $"--mysql-path={DisposableMySql.Client}", $"--db-socket={server.Socket}", "--db-user=uji", "--db-name=perusahaan"];

    private AppSession Launch(ushort columns = 200)
    {
        RequireServer();
        server.Execute("SET GLOBAL general_log = OFF; TRUNCATE mysql.general_log; SET GLOBAL log_output = 'TABLE'; SET GLOBAL general_log = ON;");
        var app = new AppSession(AppSession.App, Arguments, columns);
        LogIn(app);
        return app;
    }

    private static void LogIn(AppSession app)
    {
        app.Expect("membaca skema");
        app.Send(DisposableMySql.Password + Enter);
        app.Expect("Skema perusahaan");
        app.Expect("Enter password: ");
        app.Send(DisposableMySql.Password + Enter);
        app.Expect("mysql> ");
    }

    private static void Ask(AppSession app, string request)
    {
        app.Send(CtrlG);
        app.Expect("asisten> ");
        app.Send(request + Enter);
    }

    /// <summary>Statements the server has really received, according to its own log.</summary>
    private int Executed(string fragment) => int.Parse(server.Execute(
        $"SELECT COUNT(*) FROM mysql.general_log WHERE user_host LIKE 'uji%' AND CONVERT(argument USING utf8mb4) LIKE '%{fragment.Replace("'", "''")}%'"));

    [Fact]
    public void ClientRunsOnATerminalAndPassesOutputThrough()
    {
        using var app = Launch();
        app.Send("SELECT 6*7 AS jawaban;" + Enter);
        app.Expect("|      42 |");
        app.Expect("mysql> ");
        app.Send(@"\! tty" + Enter);
        app.Expect("/dev/pts/");
        app.Expect("mysql> ");
        app.Send("SELECT CONCAT(CHAR(27 USING utf8mb4), '[31mmerah', CHAR(27 USING utf8mb4), '[0m') AS w;" + Enter);
        app.Expect("\e[31mmerah\e[0m");
    }

    [Fact]
    public void SqlIsInsertedButRunsOnlyAfterEnter()
    {
        using var app = Launch();
        Ask(app, "tampilkan nama pegawai yang gajinya di atas 5 juta");
        const string sql = "SELECT nama_pegawai FROM pegawai WHERE gaji > 5000000;";
        app.Expect("WHERE gaji > 5000000;"); // the multi-line preview
        app.ExpectLine("mysql> " + sql);
        Thread.Sleep(700);
        Assert.Equal(0, Executed("gaji > 5000000"));
        Assert.DoesNotContain("Budi Santoso", app.Output);

        app.Send(Enter);
        app.Expect("3 rows in set");
        Assert.Contains("Budi Santoso", app.Output);
        Assert.Equal(1, Executed("gaji > 5000000")); // the same check does notice a real execution
    }

    [Theory]
    [InlineData("\r")]
    [InlineData("\r\r\r")]
    [InlineData("\r\ntampilkan semua bagian\r\n")]
    public void PastedLineBreaksNeverRunTheSql(string tail)
    {
        using var app = Launch();
        app.Send(CtrlG);
        app.Expect("asisten> ");
        app.Send("tampilkan pegawai yang kode bagiannya 77" + tail);
        app.ExpectLine("mysql> SELECT * FROM pegawai WHERE kode_bagian = 77;");
        Thread.Sleep(700);
        app.ExpectLine("mysql> SELECT * FROM pegawai WHERE kode_bagian = 77;");
        Assert.Equal(0, Executed("kode_bagian = 77"));
        app.Send(Enter);
        app.Expect("Empty set");
        Assert.Equal(1, Executed("kode_bagian = 77"));
    }

    [Fact]
    public void ASecondQuickEnterDoesNotRunTheSql()
    {
        using var app = Launch();
        Ask(app, "tampilkan pegawai yang kode bagiannya 78");
        app.ExpectLine("mysql> SELECT * FROM pegawai WHERE kode_bagian = 78;");
        app.Send(Enter);
        Thread.Sleep(600);
        Assert.Equal(0, Executed("kode_bagian = 78"));
        app.Send(Enter);
        app.Expect("Empty set");
    }

    [Fact]
    public void InsertedSqlCanBeEditedAndThenBlocksFollowUps()
    {
        using var app = Launch();
        Ask(app, "tampilkan semua data pegawai");
        app.ExpectLine("mysql> SELECT * FROM pegawai;");
        Thread.Sleep(400);
        app.Send("\x7f LIMIT 1;" + Enter);
        app.Expect("1 row in set");
        app.Expect("mysql> ");
        Assert.Equal(1, Executed("SELECT * FROM pegawai LIMIT 1"));

        Ask(app, "urutkan berdasarkan gaji tertinggi");
        app.Expect("sudah diubah manual");
    }

    [Fact]
    public void FollowUpsContinueAnUneditedQuery()
    {
        using var app = Launch();
        Ask(app, "tampilkan semua data pegawai");
        app.ExpectLine("mysql> SELECT * FROM pegawai;");
        Thread.Sleep(400);
        app.Send(Enter);
        app.Expect("5 rows in set");
        app.Expect("mysql> ");
        Ask(app, "tambahkan kondisi kode bagian lebih dari 2");
        app.ExpectLine("mysql> SELECT * FROM pegawai WHERE kode_bagian > 2;");
        app.Send(CtrlC);
        app.Expect("mysql> ");
        Ask(app, "batasi 10 data");
        app.ExpectLine("mysql> SELECT * FROM pegawai WHERE kode_bagian > 2 LIMIT 10;");
    }

    [Fact]
    public void EscapeLeavesTheInputLineEmpty()
    {
        using var app = Launch();
        app.Send(CtrlG);
        app.Expect("asisten> ");
        app.Send("tampilkan pegaw");
        app.Expect("tampilkan pegaw");
        app.Send(Escape);
        app.ExpectLine("mysql> ");
        app.Send("SELECT 'bersih' AS x;" + Enter);
        app.Expect("| bersih |");
        Assert.Equal(1, Executed("SELECT 'bersih' AS x"));
        Assert.Equal(0, Executed("pegaw "));
    }

    [Fact]
    public void ArrowKeysInTheAssistantDoNotCancelIt()
    {
        using var app = Launch();
        app.Send(CtrlG);
        app.Expect("asisten> ");
        app.Send("tampilkan \e[A\e[D\eOBsemua bagian" + Enter);
        app.ExpectLine("mysql> SELECT * FROM bagian;");
    }

    [Theory]
    [InlineData("SELECT 1", "Baris input")]          // text on the line
    [InlineData("x\x7f\x1b[D", "Baris input")]       // cursor keys: contents unknown
    [InlineData("SELECT 1\r", "belum selesai")]      // continuation prompt ->
    [InlineData("SELECT 'a\r", "belum selesai")]     // inside a string '>
    [InlineData("SELECT SLEEP(3);\r", "sedang sibuk")]
    [InlineData("SELECT SLEEP(1);\rketik", "sedang sibuk")]
    public void ShortcutIsRefusedUnlessThePromptIsClean(string before, string reason)
    {
        using var app = Launch();
        app.Send(before);
        Thread.Sleep(300);
        app.Send(CtrlG);
        app.Expect(reason);
        Assert.DoesNotContain("asisten> ", app.Output);
    }

    [Fact]
    public void TextTypedDuringAQueryBlocksTheNextPrompt()
    {
        using var app = Launch();
        app.Send("SELECT SLEEP(1);" + Enter);
        Thread.Sleep(300);
        app.Send("DROP");
        app.Expect("1 row in set");
        app.ExpectLine("mysql> DROP");
        app.Send(CtrlG);
        app.Expect("Baris input");
        Assert.DoesNotContain("asisten> ", app.Output);
    }

    [Fact]
    public void HistoryRecallBlocksAndCtrlCUnblocks()
    {
        using var app = Launch();
        app.Send("SELECT 5;" + Enter);
        app.Expect("1 row in set");
        app.Expect("mysql> ");
        app.Send("\e[A");
        app.ExpectLine("mysql> SELECT 5;");
        app.Send(CtrlG);
        app.Expect("Baris input");
        app.ExpectLine("mysql> SELECT 5;"); // the refusal did not disturb the line
        Assert.Contains(app.Rows, row => row.StartsWith("Baris input"));
        app.Send(CtrlC);
        app.Expect("mysql> ");
        Ask(app, "tampilkan semua bagian");
        app.ExpectLine("mysql> SELECT * FROM bagian;");
    }

    [Fact]
    public void RefusalKeepsTheTypedLineUsable()
    {
        using var app = Launch();
        app.Send("SELECT 11");
        app.ExpectLine("mysql> SELECT 11");
        app.Send(CtrlG);
        app.Expect("Baris input");
        app.Send("+22 AS hasil;");
        app.ExpectLine("mysql> SELECT 11+22 AS hasil;");
        Assert.DoesNotContain(app.Rows, row => row.StartsWith("Baris input")); // the message is gone
        app.Send(Enter);
        app.Expect("|    33 |");
        Assert.Equal(1, Executed("SELECT 11+22 AS hasil"));
    }

    [Fact]
    public void TheScreenStaysCorrectAtTheBottomRow()
    {
        using var app = Launch();
        for (int i = 0; i < 8; i++)
            app.Send("SELECT 1;" + Enter);
        for (int i = 0; i < 8; i++)
            app.Expect("1 row in set");
        app.ExpectLine("mysql> ");
        app.Send("SELECT 99");
        app.Send(CtrlG);
        app.Expect("Baris input");
        app.ExpectLine("mysql> SELECT 99");
        Assert.Equal("Baris input mungkin berisi teks. Tekan Ctrl+C, lalu Ctrl+G.", app.Rows[^1]);
        app.Send(CtrlC);
        app.ExpectLine("mysql> ");
        Ask(app, "tampilkan semua bagian");
        app.ExpectLine("mysql> SELECT * FROM bagian;");
        app.Send("\x7f\x7f"); // the client's own cursor arithmetic still matches the screen
        app.ExpectLine("mysql> SELECT * FROM bagia");
    }

    [Fact]
    public void ShortcutAtThePasswordPromptIsNotSentToTheClient()
    {
        RequireServer();
        using var app = new AppSession(AppSession.App, Arguments);
        app.Expect("membaca skema");
        app.Send(DisposableMySql.Password + Enter);
        app.Expect("Enter password: ");
        app.Send(CtrlG);
        app.Expect("sedang sibuk");
        app.Send(DisposableMySql.Password + Enter);
        app.Expect("mysql> ");
    }

    [Fact]
    public void AssistantCommandsStayInTheAssistant()
    {
        using var app = Launch();
        app.Send(CtrlG);
        app.Expect("asisten> ");
        foreach (var (command, answer) in new[]
        {
            (":help", ":quit-assistant"), (":schema", "kode_bagian    INT -> bagian.kode_bagian"), (":history", "Belum ada query"),
            (":explain", "Belum ada query"), (":undo", "Tidak ada query sebelumnya"), (":schema refresh", "Skema perusahaan dimuat: 3 tabel"),
            (":schema tidak_ada", "tidak ada, atau akun"), (":reset", "dilupakan"), (":apa", "Perintah :apa tidak ada"),
        })
        {
            app.Send(command + Enter);
            app.Expect(answer);
            app.Expect("asisten> ");
        }
        app.Send(":quit-assistant" + Enter);
        app.ExpectLine("mysql> ");
        Assert.Equal(0, Executed(":help"));
        app.Send("SELECT 1;" + Enter);
        app.Expect("1 row in set");
    }

    [Fact]
    public void ChangingTheDatabaseInTheClientIsPointedOut()
    {
        using var app = Launch();
        app.Send("USE kosong;" + Enter);
        app.Expect("Database changed");
        app.Expect("mysql> ");
        app.Send(CtrlG);
        app.Expect("Asisten masih memakai skema perusahaan");
    }

    [Fact]
    public void ErrorsFromTheClientAreExplained()
    {
        using var app = Launch();
        app.Send("SELECT gji FROM pegawai;" + Enter);
        app.Expect("ERROR 1054");
        app.Expect("mysql> ");
        app.Send(CtrlG);
        app.Expect("Ketik :error");
        app.Send(":error" + Enter);
        app.Expect("Mungkin maksudnya 'gaji'");
    }

    [Fact]
    public void LongSqlIsInsertedWholeOnANarrowTerminal()
    {
        using var app = Launch(columns: 60);
        var name = new string('n', 900);
        Ask(app, $"tampilkan nama pegawai, nama bagian, gaji, kota yang nama pegawainya = 'é{name}' dan gajinya di atas 5 juta");
        Thread.Sleep(1200);
        Assert.Equal(0, Executed(name));
        app.Send(Enter);
        app.Expect("Empty set");
        Assert.Equal(1, Executed($"SELECT pegawai.nama_pegawai, bagian.nama_bagian, pegawai.gaji, pegawai.kota FROM pegawai INNER JOIN bagian ON pegawai.kode_bagian = bagian.kode_bagian WHERE pegawai.nama_pegawai = 'é{name}' AND pegawai.gaji > 5000000"));
    }

    [Fact]
    public void ResizeReachesTheClient()
    {
        using var app = Launch();
        app.Resize(41, 123);
        Thread.Sleep(300);
        app.Send(@"\! stty size" + Enter);
        app.Expect("41 123");
    }

    [Fact]
    public void CtrlCStopsAQueryAndCtrlLKeepsThePromptClean()
    {
        using var app = Launch();
        app.Send("SELECT SLEEP(30);" + Enter);
        Thread.Sleep(400);
        app.Send(CtrlC);
        app.Expect("mysql> ", seconds: 10);
        app.Send("\x0c");
        app.Expect("mysql> ");
        Ask(app, "tampilkan semua bagian");
        app.ExpectLine("mysql> SELECT * FROM bagian;");
    }

    [Fact]
    public void FullScreenProgramsReceiveTheShortcut()
    {
        Assert.SkipUnless(File.Exists("/usr/bin/less"), "less is not installed");
        using var app = Launch();
        app.Send(@"\! less /etc/services" + Enter);
        app.Expect("\e[?1049h");
        Thread.Sleep(400);
        app.Send(CtrlG);
        app.Expect("/etc/services lines 1-"); // less answers Ctrl+G with its position
        app.Send("q");
        app.Expect("mysql> ");
        Ask(app, "tampilkan semua bagian");
        app.ExpectLine("mysql> SELECT * FROM bagian;");
    }

    [Fact]
    public void CtrlDEndsTheClientAndTheApplication()
    {
        using var app = Launch();
        app.Send(CtrlD);
        app.Expect("Bye");
        Assert.Equal(0, app.WaitForExit());
    }

    // ---- terminal modes ----

    private AppSession LaunchInShell()
    {
        RequireServer();
        var quoted = string.Join(' ', Arguments.Prepend(AppSession.App).Select(a => $"'{a}'"));
        var app = new AppSession("/bin/bash", ["--norc", "-c", $"stty -g; {quoted}; echo \"exit=$?\"; sleep 0.3; stty -g; echo selesai"]);
        LogIn(app);
        return app;
    }

    private static void AssertModesRestored(AppSession app)
    {
        app.Expect("selesai");
        var modes = Regex.Matches(app.Output, "^[0-9a-f]+(:[0-9a-f]+){10,}", RegexOptions.Multiline).Select(m => m.Value).ToList();
        Assert.Equal(2, modes.Count);
        Assert.Equal(modes[0], modes[1]);
    }

    private static int[] Children(int parent) =>
        [.. File.ReadAllText($"/proc/{parent}/task/{parent}/children").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)];

    /// <summary>The processes of this session only: outer helper, shell, application, inner helper, mysql.</summary>
    private static (int App, int Helper, int Client) Processes(AppSession session)
    {
        int shell = Children(session.HelperId).Single();
        int app = Children(shell).Single();
        int helper = Children(app).Single();
        return (app, helper, Children(helper).Single());
    }

    private static void Signal(string signal, int pid) => Process.Start("/bin/kill", [$"-{signal}", $"{pid}"])!.WaitForExit();

    private static void AssertGone(int pid)
    {
        for (int i = 0; i < 300 && Directory.Exists($"/proc/{pid}"); i++)
            Thread.Sleep(10);
        Assert.False(Directory.Exists($"/proc/{pid}"), $"process {pid} is still running");
    }

    [Fact]
    public void ModesAreRestoredAfterQuit()
    {
        using var app = LaunchInShell();
        app.Send("quit" + Enter);
        app.Expect("exit=0");
        AssertModesRestored(app);
    }

    [Theory]
    [InlineData("TERM", "exit=143")]
    [InlineData("HUP", "exit=129")]
    [InlineData("KILL", "exit=137")]
    public void ModesAreRestoredWhenTheApplicationIsKilled(string signal, string exit)
    {
        using var app = LaunchInShell();
        var (id, helper, client) = Processes(app);
        Signal(signal, id);
        app.Expect(exit);
        AssertModesRestored(app);
        AssertGone(helper);
        AssertGone(client);
    }

    [Fact]
    public void ModesAreRestoredWhenTheHelperOrTheClientIsKilled()
    {
        using (var app = LaunchInShell())
        {
            Signal("KILL", Processes(app).Helper);
            app.Expect("exit=1");
            AssertModesRestored(app);
        }
        using (var app = LaunchInShell())
        {
            Signal("KILL", Processes(app).Client);
            app.Expect("exit=137");
            AssertModesRestored(app);
        }
    }

    [Fact]
    public void CtrlZSuspendsAndFgResumes()
    {
        RequireServer();
        using var app = new AppSession("/bin/bash", ["--norc", "-i"], environment: new() { ["PS1"] = "shell$ " });
        app.Expect("shell$ ");
        app.Send(string.Join(' ', Arguments.Prepend(AppSession.App).Select(a => $"'{a}'")) + Enter);
        LogIn(app);
        app.Send("\x1a");
        app.Expect("Stopped");
        app.Expect("shell$ ");
        app.Send("echo di-$((40+2))" + Enter);
        app.Expect("di-42");
        app.Send("fg" + Enter);
        app.Expect("mysql> ");
        app.Send("SELECT 'lanjut' AS x;" + Enter);
        app.Expect("| lanjut |");
        app.Expect("mysql> ");
        Ask(app, "tampilkan semua bagian");
        app.ExpectLine("mysql> SELECT * FROM bagian;");
    }
}
