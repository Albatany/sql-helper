using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using MySQLPromptAssistant.LinuxTerminal.PromptDetection;
using MySQLPromptAssistant.LinuxTerminal.PtyHost;
using MySQLPromptAssistant.LinuxTerminal.TerminalState;
using MySQLPromptAssistant.PromptUi;

namespace MySQLPromptAssistant.LinuxTerminal;

public sealed record HostOptions(string HelperPath, string Client, IReadOnlyList<string> Arguments, byte Shortcut, string ShortcutName,
    IReadOnlyList<string> PromptPatterns, bool CtrlCClearsLine);

/// <summary>
/// Sits between the user's terminal and the real client. Everything passes through unchanged except the shortcut key.
/// All state is handled on one thread; readers and signal handlers only queue events.
/// </summary>
public sealed class TerminalHost
{
    private const byte CtrlC = 3, CtrlG = 7, CtrlL = 0x0c, CtrlZ = 0x1a;

    /// <summary>An answer that comes sooner than this needs no waiting message.</summary>
    private const int WaitingMessageMilliseconds = 300;

    /// <summary>A second Enter this soon after the SQL appeared was meant for the assistant, not for running the SQL.</summary>
    private const int EnterGuardMilliseconds = 300;

    /// <summary>Nobody can foresee when a model's answer appears, so an impatient Enter gets more time.</summary>
    private const int EnterGuardAfterWaitMilliseconds = 1000;

    private abstract record Event;
    private sealed record Keys(byte[] Data) : Event;
    private sealed record Pty(PtyEvent Value) : Event;
    private sealed record Resized : Event;
    private sealed record Resumed : Event;
    private sealed record Terminated(int ExitCode) : Event;

    private readonly HostOptions _options;
    private readonly IAssistant _assistant;
    private readonly PromptDetector _prompt;
    private readonly BlockingCollection<Event> _events = new(64);
    private readonly Queue<byte[]> _heldKeys = new();
    private readonly List<byte[]> _heldOutput = [];
    private readonly Tty _tty;
    private PtyProcess _pty = null!;
    private LineEditor? _editor;
    private string? _progress;
    private PtyState? _state;
    private int? _exitCode;
    private bool _statusShown;
    private bool _sqlInserted;
    private long _enterGuardEnds;

    public TerminalHost(HostOptions options, IAssistant assistant, Tty tty)
    {
        _options = options;
        _assistant = assistant;
        _tty = tty;
        _prompt = new PromptDetector(options.PromptPatterns, options.CtrlCClearsLine);
        _prompt.Output.LineCompleted += assistant.ClientPrinted;
    }

    /// <summary>Runs the client until it exits and returns its exit code. The terminal modes are restored on every way out.</summary>
    public int Run()
    {
        var signals = new List<PosixSignalRegistration>
        {
            PosixSignalRegistration.Create(PosixSignal.SIGWINCH, _ => _events.Add(new Resized())),
            PosixSignalRegistration.Create(PosixSignal.SIGCONT, _ => _events.Add(new Resumed())),
        };
        foreach (var (signal, number) in new[] { (PosixSignal.SIGHUP, 1), (PosixSignal.SIGINT, 2), (PosixSignal.SIGQUIT, 3), (PosixSignal.SIGTERM, 15) })
        {
            signals.Add(PosixSignalRegistration.Create(signal, context =>
            {
                context.Cancel = true;
                _events.Add(new Terminated(128 + number));
            }));
        }
        try
        {
            // The helper records the terminal modes when it starts, so it must start before they are changed.
            using var pty = _pty = new PtyProcess(_options.HelperPath, _tty.Size(), _options.Client, _options.Arguments, e => _events.Add(new Pty(e)));
            try
            {
                _tty.EnterRaw();
                new Thread(ReadKeys) { IsBackground = true, Name = "keyboard" }.Start();
                while (_exitCode is null)
                    Handle(Next());
                return _exitCode.Value;
            }
            finally
            {
                _tty.Restore();
            }
        }
        finally
        {
            signals.ForEach(s => s.Dispose());
        }
    }

    private void ReadKeys()
    {
        while (Tty.Read() is { Length: > 0 } data)
            _events.Add(new Keys(data));
        _events.Add(new Terminated(1));
    }

    private Event Next()
    {
        if (_heldKeys.TryDequeue(out var keys))
            return new Keys(keys);
        // A lone Escape byte is the Escape key only if nothing follows it at once.
        if (_editor is { EscapePending: true })
        {
            if (_events.TryTake(out var soon, 50))
                return soon;
            CloseAssistant();
        }
        return _events.Take();
    }

    private void Handle(Event e)
    {
        switch (e)
        {
            case Keys k:
                HandleKeys(k.Data);
                break;
            case Resized:
                _pty.Resize(_tty.Size());
                if (_editor is not null)
                    DrawInput();
                break;
            case Resumed:
                _tty.EnterRaw(); // the shell has set its own modes meanwhile
                _pty.Resize(_tty.Size());
                break;
            case Terminated t:
                _exitCode = t.ExitCode;
                break;
            case Pty { Value: var p }:
                switch (p.Kind)
                {
                    case PtyEventKind.Output when _editor is not null:
                        _heldOutput.Add(p.Data);
                        break;
                    case PtyEventKind.Output:
                        ShowOutput(p.Data);
                        break;
                    case PtyEventKind.State:
                        _state = p.State;
                        break;
                    case PtyEventKind.Exited:
                        if (_editor is not null)
                            CloseAssistant();
                        _exitCode = p.ExitCode;
                        break;
                    case PtyEventKind.StartFailed:
                        Tty.Write($"{_options.Client}: {_assistant.Say("tidak bisa dijalankan", "cannot be started")}: {Encoding.UTF8.GetString(p.Data)}\r\n");
                        _exitCode = p.ExitCode;
                        break;
                    case PtyEventKind.HelperLost:
                        Tty.Write($"\r\n{_assistant.Say("Proses terminal pembantu berhenti tiba-tiba.", "The terminal helper process stopped unexpectedly.")}\r\n");
                        _exitCode = 1;
                        break;
                }
                break;
        }
    }

    private void ShowOutput(byte[] data)
    {
        ClearStatus();
        Tty.Write(data);
        _prompt.Output.Feed(data);
    }

    // ---- keys ----

    private void HandleKeys(ReadOnlySpan<byte> keys)
    {
        while (keys.Length > 0 && _exitCode is null)
        {
            if (_editor is not null)
            {
                var result = _editor.Feed(keys, out int used);
                keys = keys[used..];
                DrawInput();
                if (result == EditorResult.Cancelled)
                    CloseAssistant();
                else if (result == EditorResult.Submitted && Submit())
                    return;
                continue;
            }

            int special = keys.IndexOfAny(_options.Shortcut, CtrlZ);
            // A full-screen program gets every key, and a terminal's reply (ESC ] ... BEL) is not the user pressing Ctrl+G.
            if (_prompt.Output.AlternateScreen || keys.StartsWith("\e]"u8))
                special = -1;
            if (special < 0)
            {
                Forward(keys);
                return;
            }
            Forward(keys[..special]);
            byte key = keys[special];
            keys = keys[(special + 1)..];
            if (key == CtrlZ)
                Suspend();
            else
                OpenAssistant();
        }
    }

    private void Forward(ReadOnlySpan<byte> keys)
    {
        if (keys.Length == 0)
            return;
        ClearStatus();
        if (_sqlInserted && Environment.TickCount64 < _enterGuardEnds && keys.IndexOfAny((byte)'\r', (byte)'\n') >= 0)
            return;
        if (_sqlInserted && keys[0] != CtrlL)
        {
            _sqlInserted = false;
            if (keys[0] is not ((byte)'\r' or (byte)'\n' or CtrlC))
                _assistant.InsertedSqlEdited();
        }
        _prompt.KeysSent(keys);
        _pty.Write(keys);
    }

    /// <summary>The client would quit on Ctrl+Z here, because its terminal has no shell to return to. Suspend the whole application instead.</summary>
    private void Suspend()
    {
        ClearStatus();
        Tty.Write("\r\n");
        _tty.Suspend();
        _pty.Resize(_tty.Size());
        Tty.Write(_prompt.Output.Line);
    }

    // ---- assistant ----

    private Refusal CheckPrompt()
    {
        // Let the client finish reacting to earlier keys, then ask the kernel what it is doing.
        Settle(() => false, 40);
        _state = null;
        _pty.QueryState();
        Settle(() => _state is not null, 500);
        return _state is { } state && _exitCode is null ? _prompt.Check(state) : Refusal.Busy;
    }

    private void Settle(Func<bool> done, int milliseconds)
    {
        long end = Environment.TickCount64 + milliseconds;
        while (!done() && _exitCode is null && end - Environment.TickCount64 is > 0 and var left)
        {
            if (!_events.TryTake(out var e, (int)left))
                return;
            if (e is Keys k)
                _heldKeys.Enqueue(k.Data);
            else
                Handle(e);
        }
    }

    private void OpenAssistant()
    {
        var refusal = CheckPrompt();
        if (refusal != Refusal.None)
        {
            ShowStatus(refusal);
            return;
        }
        ClearStatus();
        _editor = new LineEditor(_assistant.Prompt);
        Tty.Write("\r\n" + Lines(_assistant.Opening()));
        DrawInput();
    }

    private void DrawInput()
    {
        int columns = _tty.Size().Columns;
        Tty.Write(_progress is null ? _editor!.Render(columns) : "\r\e[K" + _progress[..Math.Min(_progress.Length, Math.Max(1, columns - 1))]);
    }

    /// <returns>
    /// True when the rest of a paste must be dropped: SQL is on the client's input line, where a line break would run it,
    /// or the answer took so long that the text is no longer an answer to what is on the screen.
    /// </returns>
    private bool Submit()
    {
        var (line, secret) = (_editor!.Text, _editor.Masked);
        Tty.Write("\r\n");
        var action = new AssistantAction("");
        bool waited = false;
        if (line.Trim().Length > 0)
        {
            using var cancel = new CancellationTokenSource();
            var answer = _assistant.SubmitAsync(line, secret, cancel.Token);
            if (!answer.IsCompleted)
            {
                waited = true;
                WaitFor(answer, cancel);
                if (_exitCode is not null)
                    return true;
            }
            action = answer.GetAwaiter().GetResult();
        }
        Tty.Write(Lines(action.Text));
        if (action.Insert is not null)
            return Insert(action.Insert, waited ? EnterGuardAfterWaitMilliseconds : EnterGuardMilliseconds) || waited;
        if (action.Close)
            CloseAssistant(newLine: false);
        else
        {
            _editor = new LineEditor(action.AskSecret ?? _assistant.Prompt, masked: action.AskSecret is not null);
            DrawInput();
        }
        return waited;
    }

    /// <summary>Waits for an AI model. The client, the window size and signals are served meanwhile; keys are dropped, except the ones that give up.</summary>
    private void WaitFor(Task answer, CancellationTokenSource cancel)
    {
        long start = Environment.TickCount64;
        while (!answer.IsCompleted && _exitCode is null)
        {
            if (_events.TryTake(out var e, 100))
            {
                if (e is not Keys k)
                    Handle(e);
                else if (k.Data[^1] == 0x1b || k.Data.AsSpan().IndexOfAny(CtrlC, CtrlG) >= 0)
                    cancel.Cancel();
            }
            long waited = Environment.TickCount64 - start;
            var text = _assistant.Say($"Menunggu jawaban, {waited / 1000} detik. Esc untuk batal.", $"Waiting for the answer, {waited / 1000} s. Esc to cancel.");
            if (waited >= WaitingMessageMilliseconds && text != _progress && _editor is not null)
            {
                _progress = text;
                DrawInput();
            }
        }
        if (_exitCode is not null)
            cancel.Cancel();
        else if (_progress is not null)
            Tty.Write("\r\e[K");
        _progress = null;
    }

    /// <summary>Types the SQL into the client. No Enter is sent, and text that could act as a key is refused.</summary>
    private bool Insert(string sql, int enterGuard)
    {
        if (sql.Any(char.IsControl))
            throw new InvalidOperationException("SQL for the input line must not contain control characters");
        bool quiet = _heldOutput.Count == 0;
        CloseAssistant(newLine: false);
        if (!quiet || CheckPrompt() != Refusal.None)
        {
            Tty.Write(Lines("\n" + _assistant.Say("Klien berubah selama asisten terbuka, jadi SQL tidak disisipkan. Salin manual bila perlu:",
                "The client changed while the assistant was open, so the SQL is not typed in. Copy it by hand if you need it:") + "\n" + sql));
            Tty.Write(_prompt.Output.Line);
            return false;
        }
        _heldKeys.Clear();
        _prompt.SqlInserted();
        _sqlInserted = true;
        _enterGuardEnds = Environment.TickCount64 + enterGuard;
        _pty.Write(Encoding.UTF8.GetBytes(sql));
        return true;
    }

    /// <summary>Prints the client's prompt again below the conversation. The client's cursor column is unchanged, so its display stays right.</summary>
    private void CloseAssistant(bool newLine = true)
    {
        _editor = null;
        Tty.Write((newLine ? "\r\n" : "") + _prompt.Output.Line);
        foreach (var data in _heldOutput)
            ShowOutput(data);
        _heldOutput.Clear();
    }

    private static string Lines(string text) => text.Length == 0 ? "" : text.Replace("\n", "\r\n") + "\r\n";

    // ---- status line ----

    /// <summary>
    /// Shows a short message on the row below the cursor and puts the cursor back. "\n" then "up" first makes sure that
    /// row exists, so restoring the cursor is right even at the bottom of the screen.
    /// </summary>
    private void ShowStatus(Refusal refusal)
    {
        var (reset, resetEn) = _options.CtrlCClearsLine ? ("Tekan Ctrl+C", "Press Ctrl+C") : (@"Ketik \c lalu Enter", @"Type \c and Enter");
        string message = refusal switch
        {
            Refusal.Busy => _assistant.Say("Klien sedang sibuk atau meminta kata sandi. Tunggu prompt muncul.", "The client is busy or asks for a password. Wait for its prompt."),
            Refusal.UnfinishedStatement => _assistant.Say($"SQL sebelumnya belum selesai. {reset}, lalu {_options.ShortcutName}.", $"The SQL before this is unfinished. {resetEn}, then {_options.ShortcutName}."),
            Refusal.NotEmpty => _assistant.Say($"Baris input mungkin berisi teks. {reset}, lalu {_options.ShortcutName}.", $"The input line may contain text. {resetEn}, then {_options.ShortcutName}."),
            _ => _assistant.Say("Prompt ini tidak dikenali. Lihat --prompt-pattern di panduan.", "This prompt is not recognised. See --prompt-pattern in the guide."),
        };
        ClearStatus();
        if (Environment.GetEnvironmentVariable("TERM") is null or "" or "dumb" || _prompt.Output.AlternateScreen)
        {
            Tty.Write("\a");
            return;
        }
        int room = Math.Max(1, _tty.Size().Columns - 1);
        Tty.Write($"\n\e[A\e7\r\n\e[K\e[7m{message[..Math.Min(message.Length, room)]}\e[0m\e8");
        _statusShown = true;
    }

    private void ClearStatus()
    {
        if (!_statusShown)
            return;
        _statusShown = false;
        Tty.Write("\e7\r\n\e[K\e8");
    }
}
