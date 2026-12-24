using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using MySQLPromptAssistant.WindowsTerminal.NativeMethods;

namespace TestConsole;

/// <summary>The console as the user sees it.</summary>
/// <param name="ExitCode">Of the program that the shell started; null while it runs.</param>
/// <param name="Rows">The rows of the window. The console gives U+FFFD for an emoji.</param>
/// <param name="Attributes">The colors of every cell of <paramref name="Rows"/>.</param>
public sealed record Snapshot(uint InputMode, uint OutputMode, int CursorX, int CursorY, int BufferColumns, int BufferRows, int WindowTop,
    string Title, int[] Processes, int? ExitCode, string[] Rows, ushort[][] Attributes);

/// <summary>Plays the user's shell: starts the program in its own console and stays. The test asks it what the console shows.</summary>
internal static unsafe partial class Shell
{
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WriteConsoleInputW(SafeFileHandle console, byte* records, int count, out int written);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleWindowInfo(SafeFileHandle console, [MarshalAs(UnmanagedType.Bool)] bool absolute, in Kernel32.Rect window);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleScreenBufferSize(SafeFileHandle console, Kernel32.Coord size);

    public static int Run(string questions, string answers, string[] command)
    {
        Kernel32.SetConsoleCtrlHandler(0, false); // the test runner may have been started in the background, where Ctrl+C is ignored, and programs inherit that
        using var ctrlC = PosixSignalRegistration.Create(PosixSignal.SIGINT, c => c.Cancel = true);
        using var ctrlBreak = PosixSignalRegistration.Create(PosixSignal.SIGQUIT, c => c.Cancel = true);
        using var ask = new BinaryReader(new AnonymousPipeClientStream(PipeDirection.In, questions));
        using var answer = new BinaryWriter(new AnonymousPipeClientStream(PipeDirection.Out, answers));
        using var input = Kernel32.OpenConsole("CONIN$");
        const uint terminate = 1;
        SafeProcessHandle? program = null;
        while (true)
        {
            string question;
            try
            {
                question = ask.ReadString();
            }
            catch (EndOfStreamException)
            {
                // The window is closed. A console without a visible window cannot be closed from outside, so end what runs in it.
                foreach (int id in Kernel32.ConsoleProcesses().Where(id => id != Environment.ProcessId))
                {
                    using var other = Kernel32.OpenProcess(terminate, false, id);
                    Kernel32.TerminateProcess(other, 1);
                }
                return 0;
            }
            switch (question)
            {
                case "start":
                    program = Kernel32.CreateProcess(command);
                    break;
                case "ignore Ctrl+C":
                    Kernel32.SetConsoleCtrlHandler(0, true);
                    break;
                case "environment":
                    Environment.SetEnvironmentVariable(ask.ReadString(), ask.ReadString());
                    break;
                case "keys":
                    var records = ask.ReadBytes(ask.ReadInt32());
                    fixed (byte* p = records)
                        WriteConsoleInputW(input, p, records.Length / sizeof(Kernel32.InputRecord), out _);
                    break;
                case "size":
                    SetSize(ask.ReadInt32(), ask.ReadInt32(), ask.ReadInt32());
                    break;
            }
            answer.Write(JsonSerializer.Serialize(Look(input, program)));
        }
    }

    private static Snapshot Look(SafeFileHandle input, SafeProcessHandle? program)
    {
        // Opened again every time: this is the buffer that is visible now, also when it is the second screen.
        using var output = Kernel32.OpenConsole("CONOUT$");
        Kernel32.GetConsoleScreenBufferInfo(output, out var info);
        Kernel32.GetConsoleMode(input, out uint inputMode);
        Kernel32.GetConsoleMode(output, out uint outputMode);
        var title = new char[1024];
        int length;
        fixed (char* p = title)
            length = Kernel32.GetConsoleTitleW(p, title.Length);
        int columns = info.Size.X, height = info.Window.Bottom - info.Window.Top + 1;
        var rows = new string[height];
        var attributes = new ushort[height][];
        // All rows in one call: the program can draw between two calls, and the picture would be half old and half new.
        var window = new Kernel32.CharInfo[columns * height];
        var region = info.Window with { Left = 0, Right = (short)(columns - 1) };
        fixed (Kernel32.CharInfo* p = window)
            Kernel32.ReadConsoleOutputW(output, p, new(columns, height), new(0, 0), ref region);
        for (int y = 0; y < height; y++)
        {
            var cells = window[(y * columns)..((y + 1) * columns)];
            // The second half of a wide character is marked; it is not a character of its own.
            rows[y] = string.Concat(cells.Where(c => (c.Attributes & 0x200) == 0).Select(c => c.Char == '\0' ? ' ' : c.Char)).TrimEnd();
            attributes[y] = [.. cells.Select(c => (ushort)(c.Attributes & 0xFCFF))];
        }
        int? exitCode = program is not null && Kernel32.WaitForSingleObject(program, 0) == 0 && Kernel32.GetExitCodeProcess(program, out int code) ? code : null;
        return new(inputMode, outputMode, info.Cursor.X, info.Cursor.Y - info.Window.Top, columns, info.Size.Y, info.Window.Top,
            new string(title, 0, length), Kernel32.ConsoleProcesses(), exitCode, rows, attributes);
    }

    /// <summary>For a console with a window of its own. A pseudoconsole gets its size from outside.</summary>
    private static void SetSize(int columns, int rows, int bufferRows)
    {
        using var output = Kernel32.OpenConsole("CONOUT$");
        Kernel32.GetConsoleScreenBufferInfo(output, out var info);
        // The window may never be larger than the buffer, so make it small, then set the buffer, then the window.
        SetConsoleWindowInfo(output, true, new() { Left = 0, Top = info.Window.Top, Right = 0, Bottom = info.Window.Top });
        SetConsoleScreenBufferSize(output, new(columns, bufferRows));
        Kernel32.GetConsoleScreenBufferInfo(output, out info);
        int top = Math.Clamp(info.Window.Top, Math.Max(0, info.Cursor.Y - rows + 1), Math.Max(0, bufferRows - rows));
        SetConsoleWindowInfo(output, true, new() { Left = 0, Top = (short)top, Right = (short)(columns - 1), Bottom = (short)(top + rows - 1) });
    }
}
