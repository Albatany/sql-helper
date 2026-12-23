using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using MySQLPromptAssistant.LinuxTerminal.PtyHost;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>
/// Plays the part of the terminal emulator: runs a program on an outer PTY, types into it and reads its screen.
/// MPA_TEST_APP selects another build of the application, for example the published one.
/// </summary>
public sealed class AppSession : IDisposable
{
    public static readonly string App = Environment.GetEnvironmentVariable("MPA_TEST_APP") ?? Path.Combine(AppContext.BaseDirectory, "mysql-assistant");
    public static readonly string Helper = Path.Combine(Path.GetDirectoryName(App)!, "mysql-pty-host");

    private readonly PtyProcess _pty;
    private readonly StringBuilder _output = new();
    private readonly Screen _screen;
    private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory("mpa-home-");
    private readonly ManualResetEventSlim _exited = new();
    private int _mark;

    public int ExitCode { get; private set; } = -1;
    public int HelperId => _pty.HelperId;

    /// <param name="config">The user's config.json. The language is fixed, so the tests do not depend on the locale.</param>
    public AppSession(string program, IEnumerable<string> arguments, ushort columns = 200, Dictionary<string, string>? environment = null,
        string config = """{ "language": "id" }""")
    {
        File.WriteAllText(Path.Combine(_home.CreateSubdirectory("mysql-prompt-assistant").FullName, "config.json"), config);
        var env = new Dictionary<string, string>
        {
            ["TERM"] = "xterm-256color",
            ["HOME"] = _home.FullName, // keeps the user's own configuration and mysql history out of the tests
            ["XDG_CONFIG_HOME"] = _home.FullName,
            ["MYSQL_HISTFILE"] = "/dev/null",
            ["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "../../..")),
        };
        foreach (var (key, value) in environment ?? [])
            env[key] = value;
        _screen = new Screen(30, columns);
        _pty = new PtyProcess(Helper, (30, columns), program, arguments, OnEvent, env);
    }

    private void OnEvent(PtyEvent e)
    {
        lock (_output)
        {
            switch (e.Kind)
            {
                case PtyEventKind.Output:
                    _output.Append(Encoding.UTF8.GetString(e.Data));
                    _screen.Feed(e.Data);
                    break;
                case PtyEventKind.State:
                    break;
                default:
                    ExitCode = e.ExitCode;
                    _exited.Set();
                    break;
            }
        }
    }

    public string Output { get { lock (_output) { return _output.ToString(); } } }

    /// <summary>The text of the row the cursor is on.</summary>
    public string CurrentLine { get { lock (_output) { return _screen.CurrentRow; } } }

    public string[] Rows { get { lock (_output) { return _screen.Rows; } } }

    public void Send(string keys) => _pty.Write(Encoding.UTF8.GetBytes(keys));
    public void Resize(ushort rows, ushort columns) => _pty.Resize((rows, columns));

    /// <summary>Waits for new output containing the text, and returns everything since the last wait.</summary>
    public string Expect(string text, int seconds = 15)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            lock (_output)
            {
                var fresh = _output.ToString(_mark, _output.Length - _mark);
                int at = fresh.IndexOf(text, StringComparison.Ordinal);
                if (at >= 0)
                {
                    _mark += at + text.Length;
                    return fresh[..(at + text.Length)];
                }
                if (watch.Elapsed.TotalSeconds > seconds)
                    throw new TimeoutException($"'{text}' did not appear. New output: {fresh.Replace("\e", "\\e")}");
            }
            Thread.Sleep(10);
        }
    }

    public void ExpectLine(string line)
    {
        var watch = Stopwatch.StartNew();
        while (CurrentLine != line)
        {
            if (watch.Elapsed.TotalSeconds > 10)
                Assert.Equal(line, CurrentLine);
            Thread.Sleep(10);
        }
        lock (_output)
            _mark = _output.Length;
    }

    public int WaitForExit(int seconds = 15)
    {
        Assert.True(_exited.Wait(TimeSpan.FromSeconds(seconds)), "the program did not exit. Output: " + Output.Replace("\e", "\\e"));
        return ExitCode;
    }

    public void Dispose()
    {
        _pty.Dispose();
        _home.Delete(recursive: true);
    }
}
