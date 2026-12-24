using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using MySQLPromptAssistant.WindowsTerminal.ConPtyHost;
using MySQLPromptAssistant.WindowsTerminal.NativeMethods;
using MySQLPromptAssistant.WindowsTerminal.TerminalInput;
using TestConsole;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

public enum Window
{
    /// <summary>A pseudoconsole that gets whole key events, as from Windows Terminal.</summary>
    KeyEvents,
    /// <summary>A pseudoconsole that gets plain text and terminal sequences, as from terminals without win32-input-mode.</summary>
    PlainText,
    /// <summary>A classic console. Its window exists but is not visible.</summary>
    Classic,
}

/// <summary>Plays the user's terminal window with a shell in it. The program under test runs in that shell, and the console tells what the user sees.</summary>
internal sealed class ConsoleSession : IDisposable
{
    public static readonly string TestConsole = Path.Combine(AppContext.BaseDirectory, "TestConsole.exe");

    private readonly AnonymousPipeServerStream _questions = new(PipeDirection.Out, HandleInheritability.Inheritable), _answers = new(PipeDirection.In, HandleInheritability.Inheritable);
    private readonly BinaryWriter _ask;
    private readonly BinaryReader _answer;
    private readonly PseudoConsole? _terminal;
    private readonly SafeProcessHandle _shell;
    private readonly StringBuilder _output = new();
    private readonly Window _window;

    public ConsoleSession(IReadOnlyList<string> program, int columns = 80, int rows = 25, Window window = Window.KeyEvents, Dictionary<string, string>? environment = null, bool ignoreCtrlC = false)
    {
        const uint noVisibleWindow = 0x08000000;
        _window = window;
        (_ask, _answer) = (new(_questions), new(_answers));
        string questions = _questions.GetClientHandleAsString(), answers = _answers.GetClientHandleAsString();
        string[] command = [TestConsole, "shell", questions, answers, .. program];
        nint[] inherited = [nint.Parse(questions), nint.Parse(answers)];
        if (window == Window.Classic)
        {
            _shell = Kernel32.CreateProcess(command, noVisibleWindow, "jendela pengguna", inherited: inherited);
        }
        else
        {
            _terminal = new(columns, rows, inheritCursor: false, text =>
            {
                lock (_output)
                    _output.Append(text);
            });
            _shell = _terminal.Start(command, "jendela pengguna", _ => { }, inherited);
        }
        _questions.DisposeLocalCopyOfClientHandle();
        _answers.DisposeLocalCopyOfClientHandle();
        foreach (var (name, value) in environment ?? [])
            Ask("environment", w => { w.Write(name); w.Write(value); });
        if (ignoreCtrlC)
            Ask("ignore Ctrl+C");
        Before = Look();
        Ask("start");
    }

    /// <summary>The window before the program started.</summary>
    public Snapshot Before { get; }

    /// <summary>Everything that the terminal was sent, as a pseudoconsole reports it.</summary>
    public string Output { get { lock (_output) { return _output.ToString(); } } }

    private Snapshot Ask(string question, Action<BinaryWriter>? details = null)
    {
        _ask.Write(question);
        details?.Invoke(_ask);
        _ask.Flush();
        return JsonSerializer.Deserialize<Snapshot>(_answer.ReadString())!;
    }

    public Snapshot Look() => Ask("look");

    /// <summary>Presses keys, written as in <see cref="Keys"/>.</summary>
    public void Type(string keys) => Send(Keys.Parse(keys));

    public void Send(params IEnumerable<KeyEvent> keys)
    {
        if (_terminal is not null)
        {
            _terminal.Write(string.Concat(keys.Select(k => _window == Window.KeyEvents ? KeyEncoder.Win32(k) : KeyEncoder.Terminal(k))));
            return;
        }
        var records = keys.Select(k => new Kernel32.InputRecord { Type = 1, Down = k.Down ? 1 : 0, Repeat = k.Repeat, Key = (ushort)k.Key, Scan = k.Scan, Char = k.Char, State = k.State }).ToArray();
        var bytes = MemoryMarshal.AsBytes<Kernel32.InputRecord>(records).ToArray();
        Ask("keys", w => { w.Write(bytes.Length); w.Write(bytes); });
    }

    /// <summary>All at once, as a terminal pastes. Line breaks arrive as Enter.</summary>
    public void Paste(string text)
    {
        if (_terminal is not null)
            _terminal.Write(text.Replace("\n", "\r"));
        else
            Type(text.Replace("\n", "{Enter}"));
    }

    public void Resize(int columns, int rows)
    {
        if (_terminal is not null)
            _terminal.Resize(columns, rows);
        else
            Ask("size", w => { w.Write(columns); w.Write(rows); w.Write(9001); });
    }

    /// <summary>What the last <see cref="Wait"/> waited for had certainly not happened yet at this time.</summary>
    public long NotYetAt { get; private set; }

    /// <summary>On a busy computer a test can press a key later than it should. Then the program is right to take it, and nothing has been tested.</summary>
    public static void SkipIfLate(long since, int milliseconds) =>
        Assert.SkipWhen(Environment.TickCount64 - since > milliseconds, "this computer is too busy: the test pressed a key too late");

    public Snapshot Wait(Func<Snapshot, bool> condition, string what)
    {
        const int seconds = 40; // far more than needed: with all processors busy, mysql.exe can take ten seconds for one small table
        var watch = Stopwatch.StartNew();
        while (true)
        {
            long looked = Environment.TickCount64;
            var now = Look();
            if (condition(now))
                return now;
            NotYetAt = looked;
            if (watch.Elapsed.TotalSeconds > seconds)
                throw new TimeoutException($"{what} did not come. The window ({now.BufferColumns} columns, cursor {now.CursorX},{now.CursorY}, exit code {now.ExitCode}):\n{string.Join('\n', now.Rows)}");
            Thread.Sleep(10);
        }
    }

    /// <summary>Waits until a row contains the text.</summary>
    public Snapshot Expect(string text) => Wait(s => s.Rows.Any(r => r.Contains(text)), $"'{text}'");

    /// <summary>Waits until the assistant shows that it has waited this many seconds. A busy computer can skip one, so more will do, but not more than have passed.</summary>
    public Snapshot ExpectWaiting(int seconds, Stopwatch asked) =>
        Wait(s => Enumerable.Range(seconds, Math.Max(0, (int)asked.Elapsed.TotalSeconds - seconds + 1)).Any(i => s.Rows.Any(r => r.Contains($"Menunggu jawaban, {i} detik. Esc untuk batal."))),
            $"'Menunggu jawaban, {seconds} detik. Esc untuk batal.'");

    /// <summary>Also finds a text that goes on in the next row.</summary>
    public Snapshot ExpectWrapped(string text) => Wait(s => string.Concat(s.Rows.Select(r => r.PadRight(s.BufferColumns))).Contains(text), $"'{text}'");

    /// <summary>Waits until the cursor stands right behind this text, which is all there is on its row.</summary>
    public Snapshot ExpectLine(string line) => Wait(s => s.CursorX == line.Length && s.Rows[s.CursorY] == line.TrimEnd(), $"the line '{line}' with the cursor behind it");

    public int WaitForExit() => Wait(s => s.ExitCode is not null, "the end of the program").ExitCode!.Value;

    /// <summary>Closes the window, as the user would with a click.</summary>
    public void Dispose()
    {
        if (_shell.IsClosed)
            return;
        _questions.Dispose(); // the shell leaves
        if (Kernel32.WaitForSingleObject(_shell, 500) == Kernel32.TimedOut)
            Kernel32.TerminateProcess(_shell, 1);
        _terminal?.Dispose();
        _answers.Dispose();
        _shell.Dispose();
    }
}
