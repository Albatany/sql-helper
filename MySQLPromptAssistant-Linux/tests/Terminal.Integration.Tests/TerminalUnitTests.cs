using System.Text;
using MySQLPromptAssistant.Cli.Commands;
using MySQLPromptAssistant.Cli.Configuration;
using MySQLPromptAssistant.LinuxTerminal.PromptDetection;
using MySQLPromptAssistant.LinuxTerminal.PtyHost;
using MySQLPromptAssistant.PromptUi;
using MySQLPromptAssistant.LinuxTerminal.TerminalOutput;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

public class TerminalUnitTests
{
    private static readonly PtyState Ready = new(LineEditorActive: true, InputPending: false);

    private static PromptDetector Detector(string output, params string[] patterns)
    {
        var d = new PromptDetector(patterns, ctrlCClearsLine: true);
        d.Output.Feed(Encoding.UTF8.GetBytes(output));
        return d;
    }

    [Theory]
    [InlineData("Welcome\r\nmysql> ", Refusal.None)]
    [InlineData("\r\nMariaDB [(none)]> ", Refusal.None)]
    [InlineData("\r\nMariaDB [toko]> ", Refusal.None)]
    [InlineData("\r\n\e[?2004hMariaDB [toko]> ", Refusal.None)]       // readline's bracketed paste mode
    [InlineData("\r\n\e[H\e[2Jmysql> ", Refusal.None)]                 // after Ctrl+L
    [InlineData("\r\n    -> ", Refusal.UnfinishedStatement)]
    [InlineData("\r\n    '> ", Refusal.UnfinishedStatement)]
    [InlineData("\r\n   /*> ", Refusal.UnfinishedStatement)]
    [InlineData("\r\nmysql> SELECT", Refusal.UnknownPrompt)]
    [InlineData("\r\n| mysql> ", Refusal.UnknownPrompt)]
    [InlineData("\r\nmysql>", Refusal.UnknownPrompt)]
    [InlineData("\r\n\e[3Amysql> ", Refusal.UnknownPrompt)]            // cursor moved to a row that is not tracked
    [InlineData("\r\n\e[?1049hmysql> ", Refusal.Busy)]                 // inside a full-screen program
    [InlineData("\r\n\e[?1049h\e[5;1Hteks\e[?1049lmysql> ", Refusal.None)] // and after leaving it
    [InlineData("mysql> ", Refusal.Busy)]                              // no line finished yet
    public void PromptRecognition(string output, Refusal expected) => Assert.Equal(expected, Detector(output).Check(Ready));

    [Fact]
    public void KernelStateOverridesWhatTheScreenSays()
    {
        var d = Detector("\r\nmysql> ");
        Assert.Equal(Refusal.Busy, d.Check(new(LineEditorActive: false, InputPending: false)));
        Assert.Equal(Refusal.Busy, d.Check(new(LineEditorActive: true, InputPending: true)));
    }

    [Theory]
    [InlineData("a", Refusal.NotEmpty)]
    [InlineData("ab\x7f\x7f", Refusal.None)]
    [InlineData("ab\x7f", Refusal.NotEmpty)]
    [InlineData("\x7f\x7f", Refusal.None)]
    [InlineData("\t", Refusal.NotEmpty)]
    [InlineData("\e[A", Refusal.NotEmpty)]
    [InlineData("é\x7f", Refusal.NotEmpty)]
    [InlineData("\x15", Refusal.NotEmpty)]
    [InlineData("\x0c", Refusal.None)]
    [InlineData("\r", Refusal.Busy)]                                   // Enter sent, answer not seen yet
    public void KeysSinceTheLastEnter(string keys, Refusal expected)
    {
        var d = Detector("\r\nmysql> ");
        d.KeysSent(Encoding.UTF8.GetBytes(keys));
        Assert.Equal(expected, d.Check(Ready));
    }

    [Theory]
    [InlineData(".*")]
    [InlineData("\\s*-> ")]
    [InlineData("(")]
    public void UnsafePromptPatternsAreRejected(string pattern) => Assert.ThrowsAny<ArgumentException>(() => Detector("", pattern));

    [Theory]
    [InlineData("abc\b\bX", "aXc")]
    [InlineData("abc\r\e[2G\e[K", "a")]
    [InlineData("abcdef gaj \bi", "abcdef gaji")]
    [InlineData("\e[31mab\e[0mc", "abc")]
    [InlineData("\e]0;judul\aabc", "abc")]
    [InlineData("\e]0;judul\e\\abc", "abc")]
    [InlineData("\e(Babc", "abc")]
    [InlineData("satu\r\ndua é", "dua é")]
    public void OutputTrackerFollowsTheLine(string output, string line)
    {
        // Fed byte by byte: sequences may be split anywhere.
        var t = new OutputTracker();
        foreach (byte b in Encoding.UTF8.GetBytes(output))
            t.Feed([b]);
        Assert.Equal(line, t.Line);
    }

    [Theory]
    [InlineData("gaji\r", EditorResult.Submitted, "gaji", 5)]
    [InlineData("gaji\rlagi", EditorResult.Submitted, "gaji", 5)]
    [InlineData("gajx\x7fi", EditorResult.Editing, "gaji", 6)]
    [InlineData("x\x15gaji", EditorResult.Editing, "gaji", 6)]
    [InlineData("ga\e[Aj\e[1;5Ci\eOA", EditorResult.Editing, "gaji", 16)]
    [InlineData("gaji\x03", EditorResult.Cancelled, "gaji", 5)]
    [InlineData("é💡\x7f\x7f", EditorResult.Editing, "", 8)]
    public void LineEditorKeys(string keys, EditorResult result, string text, int used)
    {
        var e = new LineEditor("> ");
        Assert.Equal(result, e.Feed(Encoding.UTF8.GetBytes(keys), out int consumed));
        Assert.Equal((text, used), (e.Text, consumed));
        Assert.False(e.EscapePending);
    }

    [Fact]
    public void LongInputNeverWraps()
    {
        var e = new LineEditor("> ");
        e.Feed(Encoding.UTF8.GetBytes(new string('a', 100) + "akhir"), out _);
        var line = e.Render(20).Replace("\r\e[K", "");
        Assert.Equal(19, line.Length);
        Assert.EndsWith("akhir", line);
    }

    [Fact]
    public void SecretsAreShownAsAsterisks()
    {
        var e = new LineEditor("API key: ", masked: true);
        e.Feed("kunci"u8, out _);
        Assert.Equal(("kunci", "\r\e[KAPI key: *****"), (e.Text, e.Render(80)));
    }

    // ---- command line and configuration ----

    private static LaunchOptions Parse(params string[] args) => LaunchOptions.Parse(args, new AppConfig());

    [Fact]
    public void DefaultClientArgumentsCarryNoSecret()
    {
        Assert.Equal(["--host=10.0.0.5", "--port=3307", "--user=ani", "--password", "--database=toko"],
            Parse("--db-host", "10.0.0.5", "--db-port=3307", "--db-user", "ani", "--db-name", "toko", "--").BuildClientArguments());
        Assert.Equal(["--socket=/run/x.sock", "--user=ani", "--password"], Parse("--db-socket", "/run/x.sock", "--db-user", "ani").BuildClientArguments());
        Assert.Equal(["--login-path=kerja", "a b", "-p"], Parse("--", "--login-path=kerja", "a b", "-p").BuildClientArguments());
    }

    [Fact]
    public void TlsChoiceAppliesToTheClientToo()
    {
        var options = Parse("--db-user", "ani", "--tls-mode", "verifyfull", "--tls-ca", "/ca.pem");
        Assert.Equal(["--host=127.0.0.1", "--port=3306", "--user=ani", "--ssl-mode=VERIFY_IDENTITY", "--ssl-ca=/ca.pem", "--password"], options.BuildClientArguments());
        Assert.Throws<UsageException>(() => options.BuildClientArguments(mariaDb: true));
    }

    [Theory]
    [InlineData("--", "-prahasia")]
    [InlineData("--", "-p\nrahasia")] // read from a file with an empty first line
    [InlineData("--", "-tprahasia")] // short options can be written together
    [InlineData("--", "--password=rahasia")]
    [InlineData("--", "--pass=rahasia")] // MariaDB's client accepts shortened names
    [InlineData("--", "--PASSWORD=rahasia")] // and ignores the letter case
    [InlineData("--", "--pa=rahasia")] // the client refuses this one, but prints it
    [InlineData("--", "--password1=rahasia")]
    [InlineData("--", "--loose-password=rahasia")] // the clients take off such prefixes
    [InlineData("--", "--skip-disable_enable-maximum_autoset-password=rahasia")] // more than one, too
    [InlineData("-prahasia")] // the "--" forgotten; the message must not repeat the password
    [InlineData("--db-password", "rahasia")]
    [InlineData("--api-key", "rahasia")]
    [InlineData("--openai-api-key=rahasia")]
    [InlineData("--db-port", "0")]
    [InlineData("--db-port", "70000")]
    [InlineData("--tls-mode", "apa")]
    [InlineData("--shortcut", "ctrl-c")]
    [InlineData("--shortcut", "g")]
    [InlineData("--tidak-ada", "x")]
    [InlineData("--db-user")]
    public void BadArgumentsAreRejectedWithoutRepeatingSecrets(params string[] args)
    {
        var e = Assert.Throws<UsageException>(() => Parse(args));
        Assert.DoesNotContain("rahasia", e.Wording.Id + e.Wording.En);
    }

    [Theory]
    [InlineData("-p")]
    [InlineData("-vvvp")]
    [InlineData("--password")]
    [InlineData("--skip-password")] // says that there is none
    [InlineData("--connect-expired-password=1")]
    [InlineData("--port=3307")]
    [InlineData("--pager=less")]
    [InlineData("--login-path=kerja")]
    [InlineData("-P3307")]
    [InlineData("-uphp")]
    [InlineData("-hprod")]
    [InlineData("-Dpenjualan")]
    [InlineData("-S/tmp/mysql.sock")]
    [InlineData("-eselect * from produk")]
    public void ArgumentsThatOnlyLookLikeAPasswordPass(string argument) => Assert.Equal([argument], Parse("--", argument).BuildClientArguments());

    [Fact]
    public void ConfigurationSuppliesDefaultsAndRefusesPasswords()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{ "host": "db.lokal", "port": 3310, "user": "ani", "shortcut": "ctrl-t", "synonyms": { "kuli": "pegawai" } }""");
            var options = LaunchOptions.Parse(["--db-user", "budi"], AppConfig.Load(path));
            Assert.Equal(("db.lokal", 3310u, "budi", "Ctrl+T"), (options.Connection.Host, options.Connection.Port, options.Connection.User, options.ShortcutName));

            File.WriteAllText(path, """{ "mode": "claude", "models": { "claude": "claude-haiku-5-5" }, "customUrl": "https://contoh.id/v1" }""");
            options = LaunchOptions.Parse(["--mode=ollama"], AppConfig.Load(path));
            Assert.Equal(("ollama", "claude-haiku-5-5", "https://contoh.id/v1"), (options.Mode, options.Ai.Models["claude"], options.Ai.CustomUrl));

            foreach (var name in new[] { "password", "apiKey", "openai" })
            {
                File.WriteAllText(path, $$"""{ "{{name}}": "rahasia" }""");
                var wording = Assert.Throws<UsageException>(() => AppConfig.Load(path)).Wording;
                Assert.DoesNotContain("rahasia", wording.Id + wording.En);
            }
        }
        finally
        {
            File.Delete(path);
        }
        Assert.Equal(new AppConfig(), AppConfig.Load("/tidak/ada.json"));
    }

    [Theory]
    [InlineData("mysql  Ver 8.4.13 for Linux on x86_64 (MySQL Community Server - GPL)", true)]
    [InlineData("mysql  Ver 9.1.0 for Linux on x86_64 (MySQL Community Server - GPL)", true)]
    [InlineData("mysql  Ver 14.14 Distrib 5.7.44, for Linux (x86_64) using  EditLine wrapper", false)]
    [InlineData("mariadb  Ver 15.1 Distrib 10.11.6-MariaDB, for debian-linux-gnu (x86_64)", false)]
    [InlineData("mariadb from 11.8.3-MariaDB, client 15.2 for debian-linux-gnu (x86_64)", false)]
    public void OnlyMySql8AndLaterIsTrustedOnCtrlC(string version, bool expected) =>
        Assert.Equal(expected, new MysqlClient("x", version).CtrlCClearsLine);
}
