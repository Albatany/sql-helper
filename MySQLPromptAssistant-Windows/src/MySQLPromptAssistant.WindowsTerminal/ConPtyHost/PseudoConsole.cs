using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using MySQLPromptAssistant.WindowsTerminal.NativeMethods;

namespace MySQLPromptAssistant.WindowsTerminal.ConPtyHost;

/// <summary>A console without a window. What its programs print comes out as terminal sequences, and what goes in is what they read as keys.</summary>
public sealed class PseudoConsole : IDisposable
{
    private const int PipeSize = 65536;

    private readonly SafePseudoConsoleHandle _console;
    private readonly AnonymousPipeServerStream _input = new(PipeDirection.Out, HandleInheritability.None, PipeSize), _output = new(PipeDirection.In, HandleInheritability.None, PipeSize);
    private readonly BlockingCollection<string> _keys = [];

    /// <param name="inheritCursor">Do not clear the screen first. The console then asks where the cursor is, and shows nothing until it is told.</param>
    /// <param name="output">Gets the text, on a thread of its own, and null after the last of it.</param>
    public PseudoConsole(int columns, int rows, bool inheritCursor, Action<string?> output)
    {
        Marshal.ThrowExceptionForHR(Kernel32.CreatePseudoConsole(new(columns, rows), _input.ClientSafePipeHandle, _output.ClientSafePipeHandle, inheritCursor ? 1u : 0, out _console));
        _input.DisposeLocalCopyOfClientHandle();
        _output.DisposeLocalCopyOfClientHandle();
        // A thread for each direction: the console stops reading keys while nobody takes its output.
        new Thread(() => ReadOutput(output)) { IsBackground = true, Name = "console output" }.Start();
        new Thread(WriteKeys) { IsBackground = true, Name = "console input" }.Start();
    }

    public void Write(string text)
    {
        try
        {
            _keys.Add(text);
        }
        catch (InvalidOperationException)
        {
            // The client has just ended.
        }
    }

    public void Resize(int columns, int rows)
    {
        try
        {
            _ = Kernel32.ResizePseudoConsole(_console, new(columns, rows));
        }
        catch (ObjectDisposedException)
        {
            // The client has just ended.
        }
    }

    /// <summary>Starts a program in this console.</summary>
    /// <param name="inherited">The only handles that it gets from this process.</param>
    public SafeProcessHandle Start(IReadOnlyList<string> command, string? title, Action<int> started, params ReadOnlySpan<nint> inherited) =>
        Kernel32.CreateProcess(command, title: title, console: _console, inherited: inherited, beforeItRuns: (_, id) => started(id));

    private void ReadOutput(Action<string?> output)
    {
        var decoder = Encoding.UTF8.GetDecoder();
        var bytes = new byte[PipeSize];
        var chars = new char[PipeSize + 1];
        using (_output)
        {
            while (_output.Read(bytes) is > 0 and var read)
            {
                int count = decoder.GetChars(bytes, 0, read, chars, 0);
                if (count > 0)
                    output(new string(chars, 0, count));
            }
        }
        output(null);
    }

    private void WriteKeys()
    {
        var encoder = Encoding.UTF8.GetEncoder(); // keeps the first half of an emoji until the second one comes
        using (_input)
        {
            foreach (string text in _keys.GetConsumingEnumerable())
            {
                var bytes = new byte[Encoding.UTF8.GetMaxByteCount(text.Length)];
                try
                {
                    _input.Write(bytes, 0, encoder.GetBytes(text, bytes, flush: false));
                }
                catch (IOException)
                {
                    return; // the console is gone
                }
            }
        }
    }

    /// <summary>
    /// Ends the console and everything in it. The output comes to its end afterwards. Before Windows 11 24H2 this waits until all of it
    /// has been taken, so it must not run on a thread that takes it.
    /// </summary>
    public void Dispose()
    {
        _console.Dispose();
        _keys.CompleteAdding();
    }
}
