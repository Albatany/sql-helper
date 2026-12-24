using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using MySQLPromptAssistant.WindowsTerminal.ConPtyHost;
using MySQLPromptAssistant.WindowsTerminal.PromptDetection;
using MySQLPromptAssistant.WindowsTerminal.TerminalInput;
using MySQLPromptAssistant.WindowsTerminal.TerminalOutput;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>A fake client in a real pseudoconsole, with the real helper.</summary>
public sealed class ClientConsoleTests : IDisposable
{
    private readonly FakeClient _fake = new("mysql", "mysql> ");
    private readonly StringBuilder _shown = new();
    private readonly List<ClientEvent> _events = [];
    private ClientConsole? _console;
    private ClientOutput? _output;

    public void Dispose()
    {
        _console?.Dispose();
        _fake.Dispose();
    }

    private void Start(string? program = null, params string[] arguments)
    {
        var start = new ClientStart([program ?? _fake.Program, .. arguments], "judul", 437, 1252, 0, 0, []);
        _output = new(new(80, 25), s => _shown.Append(s), s => _console!.Write(s), () => (1, 1));
        lock (_events)
            _console = new([Path.Combine(AppContext.BaseDirectory, "TestConsole.exe"), "helper"], start, 80, 25, Handle);
    }

    private void Handle(ClientEvent e)
    {
        lock (_events) // also waits until _console is set
        {
            if (e is ClientEvent.Output output)
                _output!.Feed(output.Text);
            _events.Add(e);
        }
    }

    private T Wait<T>(Func<T?> find, string what) where T : class
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            lock (_events)
            {
                if (find() is { } found)
                    return found;
                if (watch.Elapsed.TotalSeconds > 40)
                    throw new TimeoutException($"{what} did not come. Events: {string.Join(", ", _events.Where(e => e is not ClientEvent.Output))}. Shown: {_shown.ToString().Replace("\e", "\\e")}");
            }
            Thread.Sleep(10);
        }
    }

    private T WaitFor<T>() where T : ClientEvent => Wait(() => _events.OfType<T>().FirstOrDefault(), typeof(T).Name);

    /// <summary>Later calls look only behind the text. The codes are left out, because a newer Windows console moves the cursor between two letters.</summary>
    private void Expect(string text) => Wait(() =>
    {
        var shown = Regex.Replace(_shown.ToString(), @"\e\[[0-9;?]*[@-~]", "");
        int at = shown.IndexOf(text, StringComparison.Ordinal);
        return at < 0 ? null : _shown.Clear().Append(shown[(at + text.Length)..]);
    }, $"'{text}'");

    private void Type(string keys) => _console!.Write(string.Concat(Keys.Parse(keys).Select(KeyEncoder.Win32)));

    private int _question;

    private ConsoleState? Ask()
    {
        Thread.Sleep(100); // let the client react to earlier keys
        int question = ++_question;
        _console!.Ask(question);
        return Wait(() => _events.OfType<ClientEvent.Answer>().FirstOrDefault(a => a.Question == question), "the answer").State;
    }

    [Fact]
    public void ArgumentsArriveAsTheyAre()
    {
        Start(null, "--user=x", "dua kata", "", "\"$(id)\"", @"C:\a b\", "%PATH%", "é中");
        Expect("""argumen: --user=x|dua kata||"$(id)"|C:\a b\|%PATH%|é中""");
    }

    [Fact]
    public void TheExitCodeComesAfterTheLastOutput()
    {
        Start();
        Expect("mysql>");
        Type("quit{Enter}");
        WaitFor<ClientEvent.OutputEnded>();
        Assert.Equal(5, WaitFor<ClientEvent.Exited>().Code);
        Assert.Empty(_events.OfType<ClientEvent.HelperLost>());
        Assert.Equal(["quit"], _fake.Received);
    }

    [Fact]
    public void AClientThatCannotStartIsReported()
    {
        Start(Path.Combine(AppContext.BaseDirectory, "tidak-ada.exe"));
        Assert.NotEmpty(WaitFor<ClientEvent.StartFailed>().Message);
        WaitFor<ClientEvent.OutputEnded>();
        Assert.DoesNotContain(_events, e => e is ClientEvent.HelperLost or ClientEvent.Exited);
    }

    [Fact]
    public void TextOfAnyScriptReachesTheClient()
    {
        Start();
        Expect("mysql>");
        Type("é中😀{AltGr+Q}{Alt+130}{Enter}");
        Expect("diterima");
        _console!.Write("SELECT 'é中😀';\r"); // plain text, as SQL is typed
        Expect("diterima");
        Assert.Equal(["é中😀@é", "SELECT 'é中😀';"], _fake.Received);
    }

    [Fact]
    public void ThePromptIsSeen()
    {
        Start();
        Expect("mysql>");
        Assert.Equal(new ConsoleState(7, 0, false, "mysql> ", new string(' ', 73)), Ask());
        Type("abc{LeftArrow}");
        var typed = Ask()!;
        Assert.Equal("mysql> ab", typed.BeforeCursor);
        Assert.Equal("c", typed.AfterCursor.Trim());
        Assert.Equal(7u, typed.InputMode);
    }

    [Fact]
    public void APasswordQuestionAndUnreadKeysAreSeen()
    {
        Start();
        Expect("mysql>");
        Type("sandi{Enter}");
        Expect("Enter password:");
        Assert.Equal(1u, Ask()!.InputMode);
        Type("rahasia{Enter}spoof{Enter}");
        Expect("mysql> spoof");
        Type("abc");
        Assert.True(Ask()!.UnreadEvents > 0);
    }

    [Fact]
    public void AnotherProgramIsSeen()
    {
        Start();
        Expect("mysql>");
        Assert.False(Ask()!.OtherProgram);
        Type("anak{Enter}");
        Expect("mysql>");
        Thread.Sleep(300);
        var state = Ask()!;
        Assert.True(state.OtherProgram);
        Assert.Equal("mysql> ", state.BeforeCursor); // the text alone would have been trusted
        Type("{Enter}");
        Thread.Sleep(300);
        Assert.False(Ask()!.OtherProgram);
    }

    [Fact]
    public void CtrlCReachesTheClientOnly()
    {
        Start();
        Expect("mysql>");
        Type("abc");
        Expect("abc"); // the echo: from now on the client reads, so Ctrl+C has a line to cancel
        Type("{Ctrl+C}");
        Expect("^C");
        Expect("mysql>");
        Assert.Equal("mysql> ", Ask()!.BeforeCursor);
        Assert.Empty(_fake.Received);
    }

    [Fact]
    public void TheClientSeesTheSizeAndTheCodePagesOfTheUsersConsole()
    {
        Start();
        Expect("mysql>");
        Type("layar{Enter}");
        Expect("layar: 80x25 kode: 437/1252");
        _console!.Resize(100, 30);
        Type("layar{Enter}");
        Expect("layar: 100x30");
    }

    [Fact]
    public void TheClientEndsWithTheHelper()
    {
        Start();
        Expect("mysql>");
        using var client = _fake.Process(_events, _shown.ToString());
        using (var helper = Process.GetProcessById(_console!.HelperId))
            helper.Kill();
        WaitFor<ClientEvent.HelperLost>();
        WaitFor<ClientEvent.OutputEnded>();
        Assert.True(client.WaitForExit(5000));
        Assert.Empty(_events.OfType<ClientEvent.Exited>());
    }

    /// <summary>The user can still be typing when the client ends, and the host learns of the end a moment later.</summary>
    [Fact]
    public void AConsoleThatHasEndedIgnoresKeysAndSizes()
    {
        var console = new PseudoConsole(80, 25, inheritCursor: false, _ => { });
        console.Dispose();
        console.Write("a");
        console.Resize(90, 30);
    }

    [Fact]
    public void ClosingEndsTheClient()
    {
        Start();
        Expect("mysql>");
        using var client = _fake.Process(_events, _shown.ToString());
        _console!.Dispose();
        Assert.True(client.WaitForExit(5000));
    }
}
