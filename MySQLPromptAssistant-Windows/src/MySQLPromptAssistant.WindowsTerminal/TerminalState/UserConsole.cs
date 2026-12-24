using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using MySQLPromptAssistant.PromptUi;
using MySQLPromptAssistant.WindowsTerminal.ConPtyHost;
using MySQLPromptAssistant.WindowsTerminal.NativeMethods;
using MySQLPromptAssistant.WindowsTerminal.TerminalInput;

namespace MySQLPromptAssistant.WindowsTerminal.TerminalState;

/// <summary>
/// The user's console. System.Console is avoided on purpose: it changes modes and code pages by itself, and they stay
/// changed for the programs that come after this one.
/// </summary>
public sealed unsafe class UserConsole : IDisposable
{
    /// <summary>The output modes that this program needs.</summary>
    internal const uint Sequences = Kernel32.ProcessedOutput | Kernel32.WrapAtEndOfLine | Kernel32.VirtualTerminalProcessing | Kernel32.DisableNewlineAutoReturn;

    /// <summary>Only a change of the buffer is reported as an event. In a classic console the window can change alone.</summary>
    private const int SizeCheckMilliseconds = 250;

    private readonly SafeFileHandle _input = Kernel32.OpenConsole("CONIN$"), _output = Kernel32.OpenConsole("CONOUT$");
    private readonly uint _inputMode, _outputMode;
    private readonly ManualResetEvent _released = new(false);
    private readonly Semaphore _ctrlC = new(0, int.MaxValue), _ctrlBreak = new(0, int.MaxValue);
    private readonly List<PosixSignalRegistration> _signals = [];
    private Thread? _listener;
    private (string Text, int Row, Kernel32.CharInfo[] Covered)? _message;

    public UserConsole()
    {
        if (!Kernel32.GetConsoleMode(_input, out _inputMode) || !Kernel32.GetConsoleMode(_output, out _outputMode))
            throw new IOException("there is no console", new Win32Exception());
    }

    public static bool IsInteractive => !Console.IsInputRedirected && !Console.IsOutputRedirected;

    // ---- text ----

    public void Write(string text)
    {
        const int most = 8000; // older consoles refuse more than 64 KB at once
        fixed (char* p = text)
        {
            for (int at = 0; at < text.Length;)
            {
                int count = Math.Min(most, text.Length - at);
                if (at + count < text.Length && char.IsHighSurrogate(text[at + count - 1]))
                    count--;
                if (!Kernel32.WriteConsoleW(_output, p + at, count, out int written, 0) || written == 0)
                    throw new IOException("the console is no longer available");
                at += written;
            }
        }
    }

    private Kernel32.ScreenBufferInfo Info() =>
        Kernel32.GetConsoleScreenBufferInfo(_output, out var info) ? info : throw new IOException("the console is no longer available");

    /// <summary>The columns of the screen buffer, which can be wider than the window, and the rows of the window.</summary>
    public (int Columns, int Rows) Size() => Info() is var info ? (info.Size.X, info.Window.Bottom - info.Window.Top + 1) : default;

    /// <summary>The position of the cursor in the window, counted from 1.</summary>
    public (int Row, int Column) Cursor() => Info() is var info ? (Math.Max(1, info.Cursor.Y - info.Window.Top + 1), info.Cursor.X + 1) : default;

    /// <summary>What the client's console should have in common with this one.</summary>
    internal ClientStart ForClient(IReadOnlyList<string> command)
    {
        var title = new char[1024];
        int length;
        fixed (char* p = title)
            length = Kernel32.GetConsoleTitleW(p, title.Length);
        return new(command, new string(title, 0, Math.Min(length, title.Length)), Kernel32.GetConsoleCP(), Kernel32.GetConsoleOutputCP(), _inputMode, _outputMode,
            [.. Kernel32.ConsoleProcesses().Where(id => id != Environment.ProcessId)]);
    }

    // ---- secrets ----

    /// <summary>Asks a question and shows only asterisks for the answer. Null when the user cancels with Ctrl+C.</summary>
    public string? ReadSecret(string question)
    {
        using var ctrlBreak = PosixSignalRegistration.Create(PosixSignal.SIGQUIT, _ => Restore()); // it ends the program
        // Before the question can be seen: from then on nothing may be echoed. Ctrl+C becomes a key.
        Kernel32.SetConsoleMode(_input, _inputMode & ~(Kernel32.ProcessedInput | Kernel32.LineInput | Kernel32.EchoInput | Kernel32.VirtualTerminalInput));
        try
        {
            Write(question);
            var editor = new LineEditor(question, masked: true);
            var encoder = Encoding.UTF8.GetEncoder();
            var record = new Kernel32.InputRecord[1]; // one by one: what follows Enter is for the next reader
            while (ReadKeys(record) is { } keys)
            {
                foreach (var key in keys)
                {
                    int before = editor.Text.Length;
                    var result = editor.Feed(KeyEncoder.Editor(key, encoder), out _);
                    int added = editor.Text.Length - before;
                    Write(added >= 0 ? new string('*', added) : string.Concat(Enumerable.Repeat("\b \b", -added)));
                    if (result != EditorResult.Editing)
                        return result == EditorResult.Submitted ? editor.Text : null;
                }
            }
            return null;
        }
        finally
        {
            Restore();
            Write("\r\n");
        }
    }

    // ---- keys ----

    /// <summary>Null when the console is gone.</summary>
    private KeyEvent[]? ReadKeys(Kernel32.InputRecord[] records)
    {
        int count;
        fixed (Kernel32.InputRecord* p = records)
        {
            if (!Kernel32.ReadConsoleInputW(_input, p, records.Length, out count))
                return null;
        }
        return [.. records.Take(count).Where(r => r.Type == Kernel32.KeyEventType).Select(r => new KeyEvent(r.Down != 0, r.Repeat, (ConsoleKey)r.Key, r.Scan, r.Char, r.State))];
    }

    /// <summary>From now on this program gets every key and writes terminal sequences.</summary>
    /// <param name="pressed">Gets the keys, on a thread of its own.</param>
    /// <param name="resized">The window may have a new size.</param>
    /// <returns>False if this console cannot show terminal sequences.</returns>
    public bool TakeOver(Action<KeyEvent[]> pressed, Action resized)
    {
        if (!Kernel32.SetConsoleMode(_output, _outputMode | Sequences))
            return false;
        // Processed input stays on, because Ctrl+V in a classic console depends on it. So Ctrl+C comes as a signal.
        Kernel32.SetConsoleMode(_input, (_inputMode | Kernel32.WindowInput) & ~Kernel32.VirtualTerminalInput);
        // A shell that runs in the background passes on that Ctrl+C is ignored, and then no query could be stopped.
        Kernel32.SetConsoleCtrlHandler(0, false);
        foreach (var (signal, count) in new[] { (PosixSignal.SIGINT, _ctrlC), (PosixSignal.SIGQUIT, _ctrlBreak) })
        {
            _signals.Add(PosixSignalRegistration.Create(signal, context =>
            {
                context.Cancel = true;
                count.Release();
            }));
        }
        _listener = new Thread(() => Listen(pressed, resized)) { IsBackground = true, Name = "keyboard" };
        _listener.Start();
        return true;
    }

    private void Listen(Action<KeyEvent[]> pressed, Action resized)
    {
        const uint leftCtrl = 0x8;
        const ConsoleKey breakKey = (ConsoleKey)0x3;
        using var keyboard = new AutoResetEvent(false) { SafeWaitHandle = new(_input.DangerousGetHandle(), ownsHandle: false) };
        WaitHandle[] sources = [_released, keyboard, _ctrlC, _ctrlBreak]; // the first one wins: what was typed before Ctrl+C is passed on before it
        var records = new Kernel32.InputRecord[256];
        var size = Size();
        while (true)
        {
            switch (WaitHandle.WaitAny(sources, SizeCheckMilliseconds))
            {
                case 0:
                    return;
                case 1:
                    if (ReadKeys(records) is not { } keys)
                        return; // the console is gone, and Windows ends this program
                    if (keys.Length > 0)
                        pressed(keys);
                    break;
                case 2:
                    pressed([new(true, 1, ConsoleKey.C, 46, '\x03', leftCtrl), new(false, 1, ConsoleKey.C, 46, '\x03', leftCtrl)]);
                    break;
                case 3:
                    pressed([new(true, 1, breakKey, 70, '\x03', leftCtrl), new(false, 1, breakKey, 70, '\x03', leftCtrl)]);
                    break;
            }
            if (Size() is var now && now != size)
            {
                size = now;
                resized();
            }
        }
    }

    /// <summary>The opposite of <see cref="TakeOver"/>. Keys that nobody has read yet are left for the shell.</summary>
    public void Release()
    {
        _released.Set();
        _listener?.Join();
        _signals.ForEach(s => s.Dispose());
        _signals.Clear();
        HideMessage();
        Restore();
    }

    private void Restore()
    {
        Kernel32.SetConsoleMode(_input, _inputMode);
        Kernel32.SetConsoleMode(_output, _outputMode);
    }

    public void Dispose()
    {
        _input.Dispose();
        _output.Dispose();
        _released.Dispose();
        _ctrlC.Dispose();
        _ctrlBreak.Dispose();
    }

    // ---- one short message ----

    /// <summary>
    /// Shows a line below the cursor, or above it on the last row. Cells are written, not text: a line break could scroll the
    /// window, and the client's console would not know.
    /// </summary>
    public void ShowMessage(string text)
    {
        HideMessage();
        var info = Info();
        int row = info.Cursor.Y < info.Window.Bottom ? info.Cursor.Y + 1 : info.Cursor.Y - 1;
        if (row < info.Window.Top || ReadRow(row, info.Size.X) is not { } covered)
            return;
        text = text[..Math.Min(text.Length, info.Window.Right - info.Window.Left + 1)];
        var cells = new Kernel32.CharInfo[covered.Length];
        Array.Fill(cells, new() { Char = ' ', Attributes = info.Attributes });
        ushort inverted = (ushort)((info.Attributes & 0xF) << 4 | (info.Attributes & 0xF0) >> 4);
        for (int i = 0; i < text.Length; i++)
            cells[info.Window.Left + i] = new() { Char = text[i], Attributes = inverted };
        WriteRow(row, cells);
        _message = (text, row, covered);
    }

    /// <summary>Puts back what the message covers.</summary>
    public void HideMessage()
    {
        if (_message is not var (text, row, covered))
            return;
        _message = null;
        var info = Info();
        // A new window size can have moved the row.
        foreach (int candidate in Enumerable.Range(info.Window.Top, info.Window.Bottom - info.Window.Top + 1).Prepend(row))
        {
            if (ReadRow(candidate, info.Size.X) is not { } cells || !string.Concat(cells.Select(c => c.Char)).Contains(text))
                continue;
            Array.Fill(cells, new() { Char = ' ', Attributes = info.Attributes });
            Array.Copy(covered, cells, Math.Min(covered.Length, cells.Length));
            WriteRow(candidate, cells);
            return;
        }
    }

    private Kernel32.CharInfo[]? ReadRow(int row, int columns)
    {
        var cells = new Kernel32.CharInfo[columns];
        var region = Row(row, columns);
        fixed (Kernel32.CharInfo* p = cells)
            return Kernel32.ReadConsoleOutputW(_output, p, new(columns, 1), new(0, 0), ref region) ? cells : null;
    }

    private void WriteRow(int row, Kernel32.CharInfo[] cells)
    {
        var region = Row(row, cells.Length);
        fixed (Kernel32.CharInfo* p = cells)
            Kernel32.WriteConsoleOutputW(_output, p, new(cells.Length, 1), new(0, 0), ref region);
    }

    private static Kernel32.Rect Row(int row, int columns) => new() { Left = 0, Right = (short)(columns - 1), Top = (short)row, Bottom = (short)row };
}
