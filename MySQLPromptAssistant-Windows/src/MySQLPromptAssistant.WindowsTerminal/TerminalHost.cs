using System.Collections.Concurrent;
using System.Text;
using MySQLPromptAssistant.PromptUi;
using MySQLPromptAssistant.WindowsTerminal.ConPtyHost;
using MySQLPromptAssistant.WindowsTerminal.PromptDetection;
using MySQLPromptAssistant.WindowsTerminal.TerminalInput;
using MySQLPromptAssistant.WindowsTerminal.TerminalOutput;
using MySQLPromptAssistant.WindowsTerminal.TerminalState;

namespace MySQLPromptAssistant.WindowsTerminal;

/// <param name="Helper">The command that runs <see cref="ConPtyHost.Helper"/>.</param>
/// <param name="CtrlCClearsLine">Ctrl+C at the prompt is known to discard the input line.</param>
public sealed record HostOptions(IReadOnlyList<string> Helper, string Client, IReadOnlyList<string> Arguments, char Shortcut, string ShortcutName,
    IReadOnlyList<string> PromptPatterns, bool MariaDb, bool CtrlCClearsLine);

/// <summary>
/// Sits between the user's console and the real client. Everything passes through unchanged except the shortcut key.
/// All state is handled on one thread; the other threads only queue events.
/// </summary>
public sealed class TerminalHost
{
    /// <summary>An answer that comes sooner than this needs no waiting message.</summary>
    private const int WaitingMessageMilliseconds = 300;

    /// <summary>A second Enter this soon after the SQL appeared was meant for the assistant, not for running the SQL.</summary>
    private const int EnterGuardMilliseconds = 300;

    /// <summary>Nobody can foresee when a model's answer appears, so an impatient Enter gets more time.</summary>
    private const int EnterGuardAfterWaitMilliseconds = 1000;

    /// <summary>Keys with shorter pauses between them are a paste.</summary>
    private const int PasteGapMilliseconds = 50;

    /// <summary>The last output of a client that has ended normally arrives in a few milliseconds.</summary>
    private const int LastOutputMilliseconds = 3000;

    private abstract record Event;
    private sealed record Keys(KeyEvent[] Pressed, long Time) : Event;
    private sealed record Resized : Event;
    private sealed record Client(ClientEvent Value) : Event;

    private readonly HostOptions _options;
    private readonly IAssistant _assistant;
    private readonly UserConsole _console;
    private readonly PromptDetector _prompt;
    private readonly ClientLines _lines;
    private readonly ClientOutput _output;
    private readonly AssistantScreen _screen;
    private readonly BlockingCollection<Event> _events = [];
    private readonly SemaphoreSlim _outputRoom = new(64); // a client that prints faster than the window shows must wait; keys never do
    private readonly Queue<Keys> _heldKeys = new();
    private readonly List<string> _heldOutput = [];
    private readonly Encoder _utf8 = Encoding.UTF8.GetEncoder();
    private ClientConsole _client = null!;
    private (int Columns, int Rows) _clientSize;

    private LineEditor? _editor;
    private string _question = "";
    private string? _notice;
    private string? _offeredSql;

    private int _stateQuestion;
    private bool _stateKnown;
    private ConsoleState? _state;

    private ConsoleKey? _taken;
    private long _keyTime, _dropBefore, _enterGuardEnds;
    private int _enterGuard;
    private bool _sqlInserted;

    private int? _exitCode;
    private string? _lastWords;
    private bool _outputEnded;

    public TerminalHost(HostOptions options, IAssistant assistant, UserConsole console)
    {
        (_options, _assistant, _console) = (options, assistant, console);
        _prompt = new(options.PromptPatterns, options.MariaDb, options.CtrlCClearsLine);
        _clientSize = console.Size();
        _lines = new(_clientSize.Columns, _clientSize.Rows);
        _lines.LinePrinted += assistant.ClientPrinted;
        _lines.RowLeft += _prompt.RowLeft;
        _output = new(_lines, console.Write, text => _client.Write(text), console.Cursor);
        _screen = new(console.Write);
    }

    /// <summary>Runs the client until it exits and returns its exit code. The console is restored on every way out.</summary>
    public int Run()
    {
        var start = _console.ForClient([_options.Client, .. _options.Arguments]);
        if (!_console.TakeOver(keys => _events.Add(new Keys(keys, Environment.TickCount64)), () => _events.Add(new Resized())))
        {
            _console.Write(_assistant.Say("Konsol ini memakai mode lama. Matikan \"Use legacy console\" di Properties jendela ini, lalu buka jendela baru.",
                "This console is in its old mode. Switch off \"Use legacy console\" in the Properties of this window and open a new one.") + "\r\n");
            return 1;
        }
        try
        {
            using (_client = new ClientConsole(_options.Helper, start, _clientSize.Columns, _clientSize.Rows, Post))
            {
                while (_exitCode is null)
                    Handle(_heldKeys.TryDequeue(out var keys) ? keys : _events.Take());
                ShowLastOutput();
            }
        }
        finally
        {
            if (_screen.IsOpen)
                _screen.Close();
            if (_lastWords is not null)
                _console.Write((_console.Cursor().Column > 1 ? "\r\n" : "") + _lastWords + "\r\n");
            _console.Release();
        }
        return _exitCode.Value;
    }

    private void Post(ClientEvent e)
    {
        if (e is ClientEvent.Output)
            _outputRoom.Wait();
        _events.Add(new Client(e));
    }

    private void Handle(Event e)
    {
        switch (e)
        {
            case Keys keys:
                HandleKeys(keys);
                break;
            case Resized when _screen.IsOpen:
                FitScreen();
                break;
            case Resized:
                FitClient();
                break;
            case Client { Value: var value }:
                switch (value)
                {
                    case ClientEvent.Output output:
                        _outputRoom.Release();
                        if (_screen.IsOpen)
                            _heldOutput.Add(output.Text);
                        else
                            ShowOutput(output.Text);
                        break;
                    case ClientEvent.OutputEnded:
                        _outputEnded = true;
                        break;
                    case ClientEvent.Answer answer when answer.Question == _stateQuestion:
                        (_stateKnown, _state) = (true, answer.State);
                        break;
                    case ClientEvent.Exited exited:
                        End(exited.Code, null);
                        break;
                    case ClientEvent.StartFailed failed:
                        End(127, $"{_options.Client}: {_assistant.Say("tidak bisa dijalankan", "cannot be started")}: {failed.Message}");
                        break;
                    case ClientEvent.HelperLost:
                        End(1, _assistant.Say("Proses terminal pembantu berhenti tiba-tiba.", "The terminal helper process stopped unexpectedly."));
                        break;
                }
                break;
        }
    }

    private void ShowOutput(string text)
    {
        _console.HideMessage();
        _output.Feed(text);
        if (_sqlInserted)
            _enterGuardEnds = Environment.TickCount64 + _enterGuard; // the user sees the SQL only now
    }

    /// <summary>
    /// Tells the client's console the size of the window. Not while the assistant is open: the second screen can have another
    /// size, and the output for the new size belongs on the main one.
    /// </summary>
    private void FitClient()
    {
        var size = _console.Size();
        if (size == _clientSize)
            return;
        _clientSize = size;
        _console.HideMessage();
        _client.Resize(size.Columns, size.Rows);
        _lines.Resize(size.Columns, size.Rows);
    }

    private void End(int exitCode, string? lastWords)
    {
        if (_screen.IsOpen)
            CloseAssistant();
        (_exitCode, _lastWords) = (exitCode, lastWords);
    }

    private void ShowLastOutput()
    {
        long end = Environment.TickCount64 + LastOutputMilliseconds;
        while (!_outputEnded && end - Environment.TickCount64 is > 0 and var left && _events.TryTake(out var e, (int)left))
        {
            if (e is Client)
                Handle(e);
        }
    }

    // ---- keys ----

    private void HandleKeys(Keys keys)
    {
        _keyTime = keys.Time;
        bool edited = false;
        foreach (var key in keys.Pressed)
        {
            if (_exitCode is not null)
                return;
            if (IsTaken(key))
                continue;
            if (keys.Time < _dropBefore)
            {
                if (key.Down && !key.IsModifier)
                    _dropBefore = Math.Max(_dropBefore, keys.Time + PasteGapMilliseconds);
                continue;
            }
            if (_screen.IsOpen)
                edited |= Edit(key);
            else if (key.Down && key.Char == _options.Shortcut && OpenAssistant())
                _taken = key.Key;
            else
                Forward(key);
        }
        if (edited && _editor is not null)
            _screen.DrawInput(InputLine());
    }

    /// <summary>
    /// A key that opened or closed the assistant or sent a request has done its work until it is released. Its repetitions
    /// must not do the next thing: a held Enter would run the SQL that it has just asked for.
    /// </summary>
    private bool IsTaken(KeyEvent key)
    {
        if (key.Key != _taken)
            return false;
        if (!key.Down)
            _taken = null;
        return true;
    }

    private void Forward(KeyEvent key)
    {
        if (key.Text != '\0' || key.Down && !key.IsModifier)
        {
            _console.HideMessage();
            if (_sqlInserted)
            {
                if (key.Char is '\r' or '\n' && IsTooSoon())
                    return;
                _sqlInserted = false;
                if (key.Char is not ('\r' or '\x03' or '\e'))
                    _assistant.InsertedSqlEdited();
            }
            if (key.Text == '\r')
                _lines.NewCommand();
        }
        _prompt.KeySent(key);
        _client.Write(_output.Win32Input ? KeyEncoder.Win32(key) : KeyEncoder.Terminal(key));
    }

    /// <summary>Whether this Enter was pressed before the user could react to what is on the screen. Somebody who presses it again and again waits longer.</summary>
    private bool IsTooSoon()
    {
        if (_keyTime >= _enterGuardEnds)
            return false;
        _enterGuardEnds = Math.Max(_enterGuardEnds, _keyTime + EnterGuardMilliseconds);
        return true;
    }

    /// <summary>Something new is on the screen. Keys that were pressed before, and the rest of a paste, are no answer to it.</summary>
    private void StartGuard(int enterGuard)
    {
        long now = Environment.TickCount64;
        _dropBefore = Math.Max(now, _keyTime + PasteGapMilliseconds);
        (_enterGuard, _enterGuardEnds) = (enterGuard, now + enterGuard);
    }

    // ---- assistant ----

    private Refusal CheckPrompt()
    {
        // Let the client finish reacting to earlier keys, then ask the helper what its console looks like.
        Settle(() => false, 40);
        _stateKnown = false;
        _state = null;
        _client.Ask(++_stateQuestion);
        Settle(() => _stateKnown, 500);
        return _state is { } state && _exitCode is null ? _prompt.Check(state) : Refusal.Busy;
    }

    private void Settle(Func<bool> done, int milliseconds)
    {
        long end = Environment.TickCount64 + milliseconds;
        while (!done() && _exitCode is null && end - Environment.TickCount64 is > 0 and var left)
        {
            if (!_events.TryTake(out var e, (int)left))
                return;
            if (e is Keys keys)
                _heldKeys.Enqueue(keys);
            else
                Handle(e);
        }
    }

    /// <returns>False if another program has the console. Then the key belongs to that program.</returns>
    private bool OpenAssistant()
    {
        _console.HideMessage();
        var refusal = CheckPrompt();
        if (refusal == Refusal.OtherProgram)
            return false;
        if (refusal != Refusal.None)
        {
            _console.ShowMessage(Explain(refusal));
            return true;
        }
        _lines.Report();
        _screen.Print(_assistant.Opening());
        _client.UserSees(secondScreen: true);
        _screen.Open(_clientSize.Columns, _clientSize.Rows);
        Ask(_assistant.Prompt);
        return true;
    }

    private string Explain(Refusal refusal) => refusal switch
    {
        Refusal.Busy => _assistant.Say("Klien sedang sibuk atau meminta kata sandi. Tunggu prompt muncul.", "The client is busy or asks for a password. Wait for its prompt."),
        Refusal.UnfinishedStatement => _assistant.Say($@"SQL sebelumnya belum selesai. Ketik \c lalu Enter, lalu {_options.ShortcutName}.",
            $@"The SQL before this is unfinished. Type \c and Enter, then {_options.ShortcutName}."),
        Refusal.NotEmpty => _assistant.Say($"Baris input mungkin berisi teks. Tekan Esc, lalu {_options.ShortcutName}.", $"The input line may contain text. Press Esc, then {_options.ShortcutName}."),
        _ => _assistant.Say("Prompt ini tidak dikenali. Lihat --prompt-pattern di panduan.", "This prompt is not recognised. See --prompt-pattern in the guide."),
    };

    /// <summary>Shows an empty input line.</summary>
    private void Ask(string question, bool masked = false)
    {
        (_question, _editor, _notice, _offeredSql) = (question, new LineEditor(question, masked), null, null);
        FitScreen();
    }

    private void FitScreen()
    {
        var (columns, rows) = _console.Size();
        _screen.Resize(columns, rows);
        _screen.Draw(InputLine());
    }

    private string InputLine()
    {
        int columns = _console.Size().Columns;
        if (_notice is not null)
            return "\r\e[K" + _notice[..Math.Min(_notice.Length, Math.Max(1, columns - 1))];
        return _editor!.Render(columns - (_editor.Masked ? 0 : _editor.Text.Count(c => Cells.Width(c) == 2))); // it counts one cell per character
    }

    private static bool GoesBack(KeyEvent key) => key.Down && key.Char is '\e' or '\x03' or '\a';

    /// <returns>Whether the input line has changed.</returns>
    private bool Edit(KeyEvent key)
    {
        if (key.Text == '\0')
        {
            int rows = !key.Down ? 0 : key.Key switch
            {
                ConsoleKey.UpArrow => 1,
                ConsoleKey.DownArrow => -1,
                ConsoleKey.PageUp => _console.Size().Rows - 2,
                ConsoleKey.PageDown => 2 - _console.Size().Rows,
                _ => 0,
            };
            if (rows != 0)
            {
                _screen.Scroll(rows * key.Repeat);
                _screen.Draw(InputLine());
            }
            return false;
        }
        if (GoesBack(key))
        {
            _taken = key.Key;
            if (_offeredSql is null)
                CloseAssistant();
            else
                Ask(_assistant.Prompt);
            return false;
        }
        if (_offeredSql is { } sql)
        {
            if (key.Char is '\r' or '\n' && !IsTooSoon())
            {
                _taken = key.Key;
                Insert(sql, EnterGuardMilliseconds);
            }
            return false;
        }
        switch (_editor!.Feed(KeyEncoder.Editor(key, _utf8), out _))
        {
            case EditorResult.Submitted:
                _taken = key.Key;
                Submit();
                return false;
            case EditorResult.Cancelled: // Ctrl+D on an empty line
                _taken = key.Key;
                CloseAssistant();
                return false;
            default:
                return true;
        }
    }

    private void Submit()
    {
        var (line, secret) = (_editor!.Text, _editor.Masked);
        if (line.Trim().Length == 0)
        {
            Ask(_assistant.Prompt);
            return;
        }
        _screen.Print(_question + (secret ? "***" : line));
        using var cancel = new CancellationTokenSource();
        var answer = _assistant.SubmitAsync(line, secret, cancel.Token);
        bool waited = !answer.IsCompleted;
        if (waited)
        {
            WaitFor(answer, cancel);
            if (_exitCode is not null)
                return;
        }
        var action = answer.GetAwaiter().GetResult();
        _screen.Print(action.Text);
        int enterGuard = waited ? EnterGuardAfterWaitMilliseconds : EnterGuardMilliseconds;
        if (action.Insert is { } sql)
        {
            if (WithoutSpaces(action.Text) == WithoutSpaces(sql))
            {
                Insert(sql, enterGuard);
                return;
            }
            // There is more to read than the SQL, and it would vanish with this screen.
            _offeredSql = sql;
            _notice = _assistant.Say("Enter: ketik SQL ke mysql. Esc: kembali.", "Enter: type the SQL into mysql. Esc: back.");
            StartGuard(enterGuard);
            FitScreen();
        }
        else if (action.Close)
        {
            CloseAssistant();
        }
        else
        {
            if (waited)
                StartGuard(0);
            Ask(action.AskSecret ?? _assistant.Prompt, masked: action.AskSecret is not null);
        }
    }

    private static string WithoutSpaces(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

    /// <summary>Waits for an AI model. The client and the window size are served meanwhile; keys are dropped, except the ones that give up.</summary>
    private void WaitFor(Task answer, CancellationTokenSource cancel)
    {
        long start = Environment.TickCount64;
        _notice = "";
        FitScreen();
        while (!answer.IsCompleted && _exitCode is null)
        {
            if (_events.TryTake(out var e, 100))
            {
                if (e is not Keys)
                    Handle(e);
                foreach (var key in (e as Keys)?.Pressed ?? [])
                {
                    if (IsTaken(key) || !GoesBack(key))
                        continue;
                    _taken = key.Key;
                    cancel.Cancel();
                }
            }
            long waited = Environment.TickCount64 - start;
            string text = _assistant.Say($"Menunggu jawaban, {waited / 1000} detik. Esc untuk batal.", $"Waiting for the answer, {waited / 1000} s. Esc to cancel.");
            if (waited >= WaitingMessageMilliseconds && text != _notice && _screen.IsOpen)
            {
                _notice = text;
                _screen.DrawInput(InputLine());
            }
        }
        _notice = null;
        if (_exitCode is not null)
            cancel.Cancel();
    }

    /// <summary>Types the SQL into the client. No Enter is sent, and text that could act as a key is refused.</summary>
    private void Insert(string sql, int enterGuard)
    {
        string? obstacle = sql.Any(char.IsControl)
            ? _assistant.Say("SQL ini berisi karakter kendali, jadi tidak disisipkan:", "This SQL contains control characters, so it is not typed in:")
            : CheckPrompt() != Refusal.None || _heldOutput.Count > 0
                ? _assistant.Say("Klien berubah selama asisten terbuka, jadi SQL tidak disisipkan. Salin manual bila perlu:",
                    "The client changed while the assistant was open, so the SQL is not typed in. Copy it by hand if you need it:")
                : null;
        if (_exitCode is not null)
            return;
        if (obstacle is not null)
        {
            _screen.Print(obstacle + "\n" + sql);
            StartGuard(0);
            Ask(_assistant.Prompt);
            return;
        }
        CloseAssistant();
        _prompt.SqlInserted();
        _sqlInserted = true;
        _client.Write(sql);
        StartGuard(enterGuard);
        _enterGuardEnds = long.MaxValue; // until the client shows the SQL
    }

    /// <summary>Goes back to the client's screen, which is as the client's console left it.</summary>
    private void CloseAssistant()
    {
        (_editor, _notice, _offeredSql) = (null, null, null);
        _screen.Close();
        _client.UserSees(secondScreen: false);
        foreach (var text in _heldOutput)
            ShowOutput(text);
        _heldOutput.Clear();
        FitClient();
    }
}
