using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MySQLPromptAssistant.Tests.Shared;
using TestConsole;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>The finished program with the genuine mysql.exe and a private server. Skipped when this computer has no MySQL.</summary>
public abstract partial class RealClient(DisposableMySql server) : LauncherTestBase, IClassFixture<DisposableMySql>
{
    protected const string Prompt = "mysql> ";

    protected DisposableMySql Server => server;

    private protected string[] Arguments => ["launch", $"--mysql-path={DisposableMySql.Client}", $"--db-port={server.Port}", "--db-user=uji", "--db-name=perusahaan"];

    private protected ConsoleSession Launch(int columns = 120, int rows = 40, Window window = Window.KeyEvents, string mode = "nlp", string config = """{ "language": "id" }""", Dictionary<string, string>? environment = null)
    {
        StartLog();
        var session = Run([.. Arguments, "--mode", mode], columns, rows, window, config, environment);
        LogIn(session);
        return session;
    }

    /// <summary>The same client with the same arguments, but started by the shell.</summary>
    private protected ConsoleSession LaunchPlain(int columns = 120, int rows = 40, Window window = Window.KeyEvents)
    {
        var session = InWindow([DisposableMySql.Client!, "--host=127.0.0.1", $"--port={server.Port}", "--user=uji", "--default-character-set=utf8mb4", "--password", "--database=perusahaan"], columns, rows, window);
        LogInToTheClient(session);
        return session;
    }

    protected void StartLog()
    {
        Assert.SkipWhen(server.SkipReason is not null, server.SkipReason ?? "");
        server.Execute("SET GLOBAL general_log = OFF; TRUNCATE mysql.general_log; SET GLOBAL log_output = 'TABLE'; SET GLOBAL general_log = ON;");
    }

    private protected static void LogIn(ConsoleSession session)
    {
        session.ExpectWrapped("Kata sandi uji untuk membaca skema (Enter jika tidak ada): ");
        session.Type(DisposableMySql.Password + "{Enter}");
        session.Expect("Skema perusahaan");
        LogInToTheClient(session);
    }

    private protected static void LogInToTheClient(ConsoleSession session)
    {
        session.ExpectLine("Enter password: ");
        session.Type(DisposableMySql.Password + "{Enter}");
        session.ExpectLine(Prompt);
    }

    private protected static void Open(ConsoleSession session, string prompt = "nlp ~> ")
    {
        session.Type("{Ctrl+G}");
        session.ExpectLine(prompt);
    }

    private protected static void Ask(ConsoleSession session, string request, string prompt = "nlp ~> ")
    {
        Open(session, prompt);
        session.Type(request + "{Enter}");
    }

    /// <summary>Types a line into the client and waits for the prompt that follows.</summary>
    private protected static Snapshot Enter(ConsoleSession session, string line, string next = Prompt)
    {
        var before = session.Look();
        session.Type(line + "{Enter}");
        return session.Wait(s => s.CursorX == next.Length && s.Rows[s.CursorY] == next.TrimEnd() && !s.Rows.SequenceEqual(before.Rows), $"'{next}' after '{line}'");
    }

    /// <summary>Statements that the server has really received from this user, according to its own log.</summary>
    protected int Executed(string fragment) => int.Parse(server.Execute(
        $"SELECT COUNT(*) FROM mysql.general_log WHERE user_host LIKE 'uji%' AND CONVERT(argument USING utf8mb4) LIKE '%{fragment.Replace("'", "''")}%'"));

    /// <summary>The program in this window, and everything that it has started.</summary>
    private protected static List<Process> Family(ConsoleSession session)
    {
        var all = Process.GetProcesses().Select(p => (Process: p, Parent: Parent(p))).ToList();
        List<Process> family = [Process.GetProcessById(session.Look().Processes.Except(session.Before.Processes).Single())];
        for (int i = 0; i < family.Count; i++)
            family.AddRange(all.Where(p => p.Parent == family[i].Id && p.Process.StartTime >= family[i].StartTime).Select(p => p.Process)); // Windows uses numbers again
        return family;
    }

    private static unsafe int Parent(Process process)
    {
        const int basicInformation = 0;
        nint* information = stackalloc nint[6];
        try
        {
            return NtQueryInformationProcess(process.SafeHandle, basicInformation, information, 6 * sizeof(nint), out _) == 0 ? (int)information[5] : 0;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return 0; // a process of the system, or one that has just ended
        }
    }

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQueryInformationProcess(SafeProcessHandle process, int what, nint* information, int size, out int length);
}
