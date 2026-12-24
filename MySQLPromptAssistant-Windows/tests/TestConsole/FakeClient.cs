using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MySQLPromptAssistant.WindowsTerminal.NativeMethods;

namespace TestConsole;

/// <summary>
/// A stand-in for the client. Like the real ones it lets the console edit the input line (ReadConsoleW in line mode). It is NOT a
/// test of a real MariaDB client. It stands in a folder of its own, under the name of the client it plays; there it finds its
/// prompt (prompt.txt) and logs every line that it receives (log.txt).
/// </summary>
internal static unsafe partial class FakeClient
{
    private const uint LineMode = 0x7;
    private static readonly DirectoryInfo Folder = new(AppContext.BaseDirectory);
    private static readonly SafeFileHandle Input = Kernel32.OpenConsole("CONIN$"), Output = Kernel32.OpenConsole("CONOUT$");
    private static readonly bool IsMariaDb = Path.GetFileNameWithoutExtension(Environment.ProcessPath)!.StartsWith("mariadb", StringComparison.OrdinalIgnoreCase);

    /// <summary>Set while the client reads a line. A test cannot tell from the prompt, which appears a moment before.</summary>
    private static readonly EventWaitHandle Reads = new(false, EventResetMode.ManualReset, Folder.Name + "-membaca");

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadConsoleW(SafeFileHandle console, char* text, int count, out int read, nint control);

    public static int Version()
    {
        Console.WriteLine($"{Environment.ProcessPath}  {(IsMariaDb ? "Ver 15.1 Distrib 10.11.6-MariaDB, for Win64 (AMD64)" : "Ver 8.4.9 for Win64 on x86_64")} (tiruan)");
        return 0;
    }

    public static int Run(string[] arguments)
    {
        string folder = AppContext.BaseDirectory, prompt = File.ReadAllText(Path.Combine(folder, "prompt.txt"));
        bool late = false;
        var ctrlC = PosixSignalRegistration.Create(PosixSignal.SIGINT, c => c.Cancel = true); // never disposed: the signal can come later than the end of ReadConsoleW
        var ctrlBreak = PosixSignalRegistration.Create(PosixSignal.SIGQUIT, c => { c.Cancel = true; Print("^Break\n"); });
        Print($"argumen: {string.Join('|', arguments)}\npid: {Environment.ProcessId}\n");
        while (true)
        {
            Print(prompt);
            var line = ReadLine(IsMariaDb ? null : LineMode, late);
            late = false;
            if (line is null)
            {
                GC.KeepAlive((ctrlC, ctrlBreak));
                if (IsMariaDb)
                    return 1; // the real one quits: "Ctrl-C -- exit!"
                Print("^C\n");
                continue;
            }
            File.AppendAllText(Path.Combine(folder, "log.txt"), line + "\n");
            switch (line)
            {
                case "quit":
                    return 5;
                case "spoof": // looks like a prompt, but nothing reads there
                    Print(prompt);
                    WhenTold(() => Print("\n"));
                    break;
                case "tidur": // a query that takes long
                    WhenTold(() => { });
                    break;
                case "telat": // at the next prompt, what is typed cannot be seen for a while
                    late = true;
                    break;
                case "belum":
                    Print("    -> ");
                    File.AppendAllText(Path.Combine(folder, "log.txt"), ReadLine(IsMariaDb ? null : LineMode) + "\n");
                    break;
                case "sandi":
                    Print("Enter password: ");
                    ReadLine(Kernel32.ProcessedInput);
                    Print("\n");
                    break;
                case "anak":
                    using (var child = Kernel32.CreateProcess([Path.Combine(folder, "TestConsole.exe"), "anak"]))
                        Kernel32.WaitForSingleObject(child, Kernel32.NoTimeout);
                    break;
                case "layar":
                    Kernel32.GetConsoleScreenBufferInfo(Output, out var info);
                    Print($"layar: {info.Size.X}x{info.Window.Bottom - info.Window.Top + 1} kode: {Kernel32.GetConsoleCP()}/{Kernel32.GetConsoleOutputCP()}\n");
                    break;
                case "siapa": // this process and the helper
                    Print($"proses: {Environment.ProcessId} {Kernel32.ConsoleProcesses().Single(id => id != Environment.ProcessId)}\n");
                    break;
                case "galat":
                    Print("ERROR 1054 (42S22): Unknown column 'nma' in 'field list'\n");
                    break;
                case "nanti" or "nanti-prompt" or "nanti-keluar": // prints by itself while the prompt waits, as a server message would
                    new Thread(() =>
                    {
                        WhenTold(() => Print(line switch { "nanti" => "tiba-tiba\n", "nanti-prompt" => "tiba-tiba\n" + prompt, _ => "selesai\n" }));
                        if (line == "nanti-keluar")
                            Environment.Exit(7);
                    }) { IsBackground = true }.Start();
                    break;
                default:
                    Print("diterima\n");
                    break;
            }
        }
    }

    /// <summary>What a command after \! can be: another program with the same prompt.</summary>
    public static int AnotherProgram()
    {
        Print("mysql> ");
        ReadLine(LineMode);
        return 0;
    }

    /// <summary>Waits for the test, as a fixed time can be too short on a busy computer.</summary>
    private static void WhenTold(Action next)
    {
        using var go = new EventWaitHandle(false, EventResetMode.ManualReset, Folder.Name);
        go.WaitOne();
        next();
        go.Reset();
    }

    private static void Print(string text)
    {
        fixed (char* p = text)
            Kernel32.WriteConsoleW(Output, p, text.Length, out _, 0);
    }

    /// <summary>Null after Ctrl+C.</summary>
    private static string? ReadLine(uint? mode, bool late = false)
    {
        const int operationAborted = 995;
        var buffer = new char[24_530]; // as MySQL 8.4
        Kernel32.GetConsoleMode(Input, out uint before);
        if (mode is not null)
            Kernel32.SetConsoleMode(Input, mode.Value);
        Reads.Set();
        if (late)
        {
            // First it takes every key as if it were reading, so the program finds nothing wrong. Then it leaves them where they are.
            using (var go = new EventWaitHandle(false, EventResetMode.ManualReset, Folder.Name))
            {
                Kernel32.InputRecord key;
                while (!go.WaitOne(1))
                    while (Kernel32.GetNumberOfConsoleInputEvents(Input, out int unread) && unread > 0)
                        Kernel32.ReadConsoleInputW(Input, &key, 1, out _);
                go.Reset();
            }
            WhenTold(() => { });
        }
        int read, error;
        fixed (char* p = buffer)
        {
            ReadConsoleW(Input, p, buffer.Length, out read, 0);
            error = Marshal.GetLastPInvokeError();
        }
        Reads.Reset();
        if (mode is not null)
            Kernel32.SetConsoleMode(Input, before);
        return read == 0 && error == operationAborted ? null : new string(buffer, 0, read).TrimEnd('\r', '\n');
    }
}
