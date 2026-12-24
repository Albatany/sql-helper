using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TestConsole;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>The finished program in a console. MPA_TEST_APP selects another build of it, for example the published one.</summary>
public abstract class LauncherTestBase : IDisposable
{
    public static readonly string App = Environment.GetEnvironmentVariable("MPA_TEST_APP") ?? Path.Combine(AppContext.BaseDirectory, "MySQLPromptAssistant.exe");

    private readonly DirectoryInfo _appData = Directory.CreateTempSubdirectory("mpa-appdata-"); // keeps the user's own configuration out of the tests
    private readonly List<ConsoleSession> _sessions = [];

    public static TheoryData<Window> Windows => new(Window.KeyEvents, Window.PlainText, Window.Classic);

    public virtual void Dispose()
    {
        _sessions.ForEach(s => s.Dispose());
        _appData.Delete(recursive: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>The variables for the program. Keys that the developer has set do not reach it.</summary>
    private protected Dictionary<string, string> Variables(string config, Dictionary<string, string>? more = null)
    {
        File.WriteAllText(Path.Combine(_appData.CreateSubdirectory("mysql-prompt-assistant").FullName, "config.json"), config);
        var result = new Dictionary<string, string> { ["APPDATA"] = _appData.FullName, ["OPENAI_API_KEY"] = "", ["GEMINI_API_KEY"] = "", ["ANTHROPIC_API_KEY"] = "", ["MPA_API_KEY"] = "", ["OLLAMA_HOST"] = "" };
        foreach (var (name, value) in more ?? [])
            result[name] = value;
        return result;
    }

    /// <param name="config">The user's config.json. The language is fixed, so the tests do not depend on this Windows.</param>
    private protected ConsoleSession Run(string[] arguments, int columns = 200, int rows = 30, Window window = Window.KeyEvents, string config = """{ "language": "id" }""", Dictionary<string, string>? environment = null) =>
        InWindow([App, .. arguments], columns, rows, window, Variables(config, environment));

    private protected ConsoleSession InWindow(string[] program, int columns, int rows, Window window, Dictionary<string, string>? environment = null)
    {
        var session = new ConsoleSession(program, columns, rows, window, environment);
        _sessions.Add(session);
        return session;
    }
}

/// <summary>From the command line to the prompt of the client, with a stand-in for the client and without a server.</summary>
public sealed class LauncherTests : LauncherTestBase
{
    private readonly FakeClient _client = new("mysql", "mysql> ");

    public override void Dispose()
    {
        base.Dispose();
        _client.Dispose();
    }

    private ConsoleSession Launch(params string[] options) => Run(["launch", $"--mysql-path={_client.Program}", "--db-user=ani", .. options]);

    private void ToThePrompt(ConsoleSession session)
    {
        session.ExpectLine("Kata sandi ani untuk membaca skema (Enter jika tidak ada): ");
        session.Type("{Enter}");
        ExpectPrompt(session);
    }

    private Snapshot ExpectPrompt(ConsoleSession session)
    {
        var seen = session.ExpectLine("mysql> ");
        _client.WaitUntilItReads();
        return seen;
    }

    private List<Process> ClientAndHelper(ConsoleSession session)
    {
        session.Type("siapa{Enter}");
        var processes = session.Expect("proses: ").Rows.Single(r => r.StartsWith("proses: ")).Split(' ')[1..].Select(id => Process.GetProcessById(int.Parse(id))).ToList();
        ExpectPrompt(session);
        return processes;
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void FromTheStartToTheEnd(Window window)
    {
        var session = Run(["launch", $"--mysql-path={_client.Program}", "--db-user=ani"], window: window);
        session.ExpectWrapped($"Klien: {_client.Program} (Ver 8.4.9 for Win64 on x86_64 (tiruan))");
        session.ExpectLine("Kata sandi ani untuk membaca skema (Enter jika tidak ada): ");
        session.Type("rahasia{Enter}");
        var ready = ExpectPrompt(session);
        int question = Array.IndexOf(ready.Rows, "Kata sandi ani untuk membaca skema (Enter jika tidak ada): *******");
        Assert.Equal([
            "Database belum dipilih. Di asisten, ketik :schema <nama_database>.",
            "Tekan Ctrl+G di prompt mysql yang kosong untuk membuka asisten.",
            "",
            "argumen: --host=127.0.0.1|--port=3306|--user=ani|--default-character-set=utf8mb4|--password",
        ], ready.Rows[(question + 1)..(question + 5)]);

        session.Type("{Ctrl+G}");
        session.ExpectLine("nlp ~> ");
        session.Type("{Esc}");
        session.ExpectLine("mysql> ");
        session.Type("quit{Enter}");
        Assert.Equal(5, session.WaitForExit());
        var after = session.Look();
        Assert.Equal((session.Before.InputMode, session.Before.OutputMode, session.Before.Title), (after.InputMode, after.OutputMode, after.Title));
        Assert.DoesNotContain("rahasia", session.Output);
        Assert.Equal(["quit"], _client.Received);
    }

    [Fact]
    public void ArgumentsReachTheClientOneByOne()
    {
        var session = Launch("--", "a b", "c\"d", @"e\", "%PATH%", "f&g", "", "-h127.0.0.1", "é中");
        ToThePrompt(session);
        session.Expect("argumen: a b|c\"d|e\\|%PATH%|f&g||-h127.0.0.1|é中");
    }

    [Theory]
    [InlineData("{Ctrl+C}")]
    [InlineData("rahasia{Ctrl+C}")]
    public void CtrlCAtThePasswordEndsTheProgram(string keys)
    {
        var session = Launch();
        session.ExpectLine("Kata sandi ani untuk membaca skema (Enter jika tidak ada): ");
        session.Type(keys);
        Assert.Equal(130, session.WaitForExit());
        var after = session.Look();
        Assert.Equal((session.Before.InputMode, session.Before.OutputMode), (after.InputMode, after.OutputMode));
        Assert.DoesNotContain(after.Rows, r => r.Contains("argumen:") || r.Contains("rahasia"));
    }

    /// <summary>The finished program is larger than the host of the other tests, so Windows needs longer to end it, and tells the helper first that its console closes.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AKilledProgramLeavesTheConsoleInOrder(bool assistantOpen)
    {
        var session = Launch();
        ToThePrompt(session);
        var others = ClientAndHelper(session);
        if (assistantOpen)
        {
            session.Type("{Ctrl+G}");
            session.ExpectLine("nlp ~> ");
        }
        Process.GetProcessById(session.Look().Processes.Except(session.Before.Processes).Single()).Kill();
        var after = session.Wait(s => (s.InputMode, s.OutputMode) == (session.Before.InputMode, session.Before.OutputMode), "the old modes of the console");
        Assert.Contains("mysql> siapa", after.Rows); // the main screen
        Assert.All(others, p => Assert.True(p.WaitForExit(5000)));
    }

    /// <summary>The shell reads its next line a few milliseconds later. If it did so on the second screen and that went away, the console of Windows 11 would crash.</summary>
    [Theory]
    [InlineData("cmd.exe /d /k prompt $$$G$S", false)]
    [InlineData("cmd.exe /d /k prompt $$$G$S", true)]
    [InlineData(@"WindowsPowerShell\v1.0\powershell.exe -NoLogo -NoProfile -NoExit -Command Set-PSReadLineOption -HistorySaveStyle SaveNothing; function prompt { '$> ' }", false)]
    [InlineData(@"WindowsPowerShell\v1.0\powershell.exe -NoLogo -NoProfile -NoExit -Command Set-PSReadLineOption -HistorySaveStyle SaveNothing; function prompt { '$> ' }", true)]
    public void TheShellGoesOnAfterAKilledProgram(string shell, bool assistantOpen)
    {
        // On a busy computer the shell can be quicker than the helper. Then it goes on on the second screen.
        Assert.True(Enumerable.Range(0, 3).Any(_ => MainScreenIsBack(shell, assistantOpen)), "three times the main screen did not come back");
    }

    private bool MainScreenIsBack(string shell, bool assistantOpen)
    {
        var session = InWindow([.. $@"{Environment.SystemDirectory}\{shell}".Split(' ')], 200, 30, Window.KeyEvents, Variables("""{ "language": "id" }"""));
        session.ExpectLine("$> ");
        session.Type($"{(shell.StartsWith("cmd") ? "" : "& ")}\"{App}\" launch \"--mysql-path={_client.Program}\" --db-user=ani{{Enter}}");
        ToThePrompt(session);
        if (assistantOpen)
        {
            session.Type("{Ctrl+G}");
            session.ExpectLine("nlp ~> ");
        }
        session.Look().Processes.Select(Process.GetProcessById).Single(p => p.ProcessName == Path.GetFileNameWithoutExtension(App)).Kill();
        var after = session.ExpectLine("$> ");
        Thread.Sleep(200); // the helper is through
        session.Type("echo halo{Enter}");
        session.Wait(s => s.Rows[s.CursorY] == "$>" && s.Rows[..s.CursorY].Contains("halo"), "the next prompt of the shell");
        return after.Rows[..after.CursorY].Contains("mysql>");
    }

    /// <summary>A crash report of Windows contains the environment variables, and with them an API key.</summary>
    [Fact]
    public void WindowsReportsACrashOfTheClientOnly()
    {
        var session = Launch();
        ToThePrompt(session);
        var program = Process.GetProcessById(session.Look().Processes.Except(session.Before.Processes).Single());
        Assert.Equal([true, false, false], [.. ClientAndHelper(session).Append(program).Select(ReportsCrashes)]);

        static bool ReportsCrashes(Process process)
        {
            const int defaultHardErrorMode = 12, noCrashReport = 2;
            Assert.Equal(0, NtQueryInformationProcess(process.SafeHandle, defaultHardErrorMode, out int mode, sizeof(int), 0));
            return (mode & noCrashReport) == 0;
        }
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(SafeProcessHandle process, int what, out int value, int size, nint returned);

    [Fact]
    public void WithoutAServerTheClientStartsAnyway()
    {
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        var session = Launch($"--db-port={port}", "--db-name=toko");
        session.ExpectLine("Kata sandi ani untuk membaca skema (Enter jika tidak ada): ");
        session.Type("{Enter}");
        session.Expect("mysql tetap dijalankan. Coba lagi dari asisten dengan :schema <nama_database>.");
        session.ExpectLine("mysql> ");
        session.Expect($"argumen: --host=127.0.0.1|--port={port}|--user=ani|--default-character-set=utf8mb4|--password|--database=toko");
    }

    [Fact]
    public void AModeCanBeChosenAtTheStart()
    {
        var session = Launch("--mode=apa");
        ToThePrompt(session);
        session.Expect("Mode 'apa' tidak ada.");

        session = Launch("--mode=openai");
        session.ExpectLine("Kata sandi ani untuk membaca skema (Enter jika tidak ada): ");
        session.Type("{Enter}");
        session.ExpectLine("API key: ");
        session.Type("kunci-uji{Enter}");
        ExpectPrompt(session);
        session.Expect("API key: *********");
        session.Type("{Ctrl+G}");
        session.ExpectLine("openai ~> ");
        Assert.DoesNotContain("kunci-uji", session.Output);
    }

    [Fact]
    public void TheClientIsFoundInPath()
    {
        var session = Run(["launch", "--db-user=ani", "--shortcut=ctrl-t"], environment: new() { ["PATH"] = Path.GetDirectoryName(_client.Program)! });
        ToThePrompt(session);
        session.Type("{Ctrl+T}");
        session.ExpectLine("nlp ~> ");
    }

    [Fact]
    public void ProblemsAreReportedInOneLine()
    {
        void Ends(ConsoleSession session, string message, int code = 2)
        {
            session.ExpectWrapped(message);
            Assert.Equal(code, session.WaitForExit());
        }
        var broken = Path.Combine(Path.GetDirectoryName(_client.Program)!, "rusak.exe");
        File.WriteAllText(broken, "");
        Ends(Run(["launch", "--mysql-path", broken]), $"Klien '{broken}' tidak bisa dijalankan: ");
        Ends(Run(["launch", "--password=rahasia"]), "Kata sandi dan API key tidak boleh ditulis di baris perintah");
        Ends(Run(["launch"], config: """{ "password": "rahasia" }"""), " 1 ($.password) "); // the language is not known yet
        Ends(Run(["launch"], config: """{ "language": "fr" }"""), "\"language\"");
        var pattern = Launch("--prompt-pattern=(");
        pattern.ExpectLine("Kata sandi ani untuk membaca skema (Enter jika tidak ada): ");
        pattern.Type("{Enter}");
        Ends(pattern, "Pola prompt tidak valid: ");
        Ends(Run([]), "MySQLPromptAssistant --help | --version");
        Ends(Run(["--help"]), "MySQLPromptAssistant --help | --version", code: 0);
    }

    // ---- without a console ----

    private (int Code, string Output) Redirected(params string[] arguments)
    {
        var start = new ProcessStartInfo(App, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var (name, value) in Variables("""{ "language": "id" }"""))
            start.Environment[name] = value;
        using var p = Process.Start(start)!;
        p.StandardInput.Close();
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(20_000))
        {
            p.Kill(entireProcessTree: true);
            throw new TimeoutException("the program did not end");
        }
        return (p.ExitCode, output.Result);
    }

    [Fact]
    public void OutputCanBeRedirectedButTheClientNeedsATerminal()
    {
        Assert.Equal((0, "MySQLPromptAssistant 0.2.0-alpha.1\r\n"), Redirected("--version"));
        Assert.Contains("--mysql-path PATH", Redirected("--help").Output);
        var (code, output) = Redirected("launch", $"--mysql-path={_client.Program}");
        Assert.Equal((2, "Perintah ini harus dijalankan langsung di terminal, bukan lewat pipa atau berkas.\r\n"), (code, output));
    }

    [Fact]
    public void TheVerbOfTheHelperIsOfNoUseByHand()
    {
        Assert.NotEqual(0, Redirected("--terminal-helper", "1", "2").Code);
        Assert.Equal(2, Redirected("--terminal-helper").Code);
    }
}
