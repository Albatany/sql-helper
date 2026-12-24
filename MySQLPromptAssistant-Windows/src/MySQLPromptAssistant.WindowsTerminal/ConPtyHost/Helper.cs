using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MySQLPromptAssistant.WindowsTerminal.NativeMethods;
using MySQLPromptAssistant.WindowsTerminal.PromptDetection;
using MySQLPromptAssistant.WindowsTerminal.TerminalState;

namespace MySQLPromptAssistant.WindowsTerminal.ConPtyHost;

/// <summary>
/// A second copy of this program inside the client's console, because only a process that is attached to a console can look at it.
/// It starts the client, answers questions, and ends with the client. It never writes to that console and never changes a mode.
/// </summary>
public static unsafe class Helper
{
    private const byte Answered = 1, Exited = 2, StartFailed = 3;

    /// <summary>In place of a question: the host knows that the client has ended. Without it, the end of the pipe means that the host was killed.</summary>
    internal const int Leave = -1;

    /// <summary>In place of a question: what the user's console shows from now on.</summary>
    internal const int SecondScreen = -2, MainScreen = -3;

    internal static void SendStart(BinaryWriter pipe, ClientStart start)
    {
        pipe.Write(Environment.ProcessId);
        pipe.Write(start.InputMode);
        pipe.Write(start.OutputMode);
        pipe.Write(start.OtherProcesses.Count);
        foreach (int id in start.OtherProcesses)
            pipe.Write(id);
        pipe.Write(start.InputCodePage);
        pipe.Write(start.OutputCodePage);
        pipe.Write(start.Command.Count);
        foreach (string part in start.Command)
            pipe.Write(part);
        pipe.Flush();
    }

    internal static ClientEvent ReadEvent(BinaryReader pipe) => pipe.ReadByte() switch
    {
        Answered => new ClientEvent.Answer(pipe.ReadInt32(), pipe.ReadBoolean() ? new(pipe.ReadUInt32(), pipe.ReadInt32(), pipe.ReadBoolean(), pipe.ReadString(), pipe.ReadString()) : null),
        Exited => new ClientEvent.Exited(pipe.ReadInt32()),
        StartFailed => new ClientEvent.StartFailed(pipe.ReadString()),
        _ => throw new IOException("unknown message from the helper"),
    };

    /// <param name="questions">Handle of the pipe from the host, as a number.</param>
    /// <param name="answers">Handle of the pipe to the host.</param>
    public static int Run(string questions, string answers)
    {
        using var ask = new BinaryReader(new AnonymousPipeClientStream(PipeDirection.In, questions));
        using var answer = new BinaryWriter(new AnonymousPipeClientStream(PipeDirection.Out, answers));
        var user = new UserConsoleRescue(ask.ReadInt32(), ask.ReadUInt32(), ask.ReadUInt32(), [.. Enumerable.Range(0, ask.ReadInt32()).Select(_ => ask.ReadInt32())]);
        // Handlers of its own. The client would inherit a general "ignore Ctrl+C", and could then not stop a query.
        using var ctrlC = PosixSignalRegistration.Create(PosixSignal.SIGINT, c => c.Cancel = true);
        using var ctrlBreak = PosixSignalRegistration.Create(PosixSignal.SIGQUIT, c => c.Cancel = true);
        using var closed = PosixSignalRegistration.Create(PosixSignal.SIGHUP, c =>
        {
            user.ConsoleCloses();
            c.Cancel = true; // Attaching to another console made Windows forget its list of handlers. It would crash on the way to the next one.
        });

        // As if the client were in the user's own console.
        Kernel32.SetConsoleCP(ask.ReadUInt32());
        Kernel32.SetConsoleOutputCP(ask.ReadUInt32());
        string[] command = [.. Enumerable.Range(0, ask.ReadInt32()).Select(_ => ask.ReadString())];

        using var job = Kernel32.CreateKillOnCloseJob();
        int clientId = 0;
        SafeProcessHandle client;
        try
        {
            client = Kernel32.CreateProcess(command, Kernel32.DefaultErrorMode, beforeItRuns: (process, id) =>
            {
                clientId = id;
                Kernel32.AssignProcessToJobObject(job, process); // if this fails, the console still ends the client when it closes
            });
        }
        catch (Win32Exception e)
        {
            answer.Write(StartFailed);
            answer.Write(e.Message);
            return 127;
        }
        int code = 1;
        new Thread(() =>
        {
            _ = Kernel32.WaitForSingleObject(client, Kernel32.NoTimeout);
            Kernel32.GetExitCodeProcess(client, out code);
            try
            {
                lock (answer)
                {
                    answer.Write(Exited);
                    answer.Write(code);
                    answer.Flush();
                }
            }
            catch (IOException)
            {
                // The host ended first.
            }
        }) { IsBackground = true, Name = "end of the client" }.Start();

        using var input = Kernel32.OpenConsole("CONIN$");
        try
        {
            var bytes = new byte[sizeof(int)];
            // ReadInt32 would throw at the end of the pipe, and that takes time that the rescue does not have.
            while (ask.BaseStream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) == bytes.Length)
            {
                int question = BitConverter.ToInt32(bytes);
                if (question == Leave)
                    return code;
                if (question is SecondScreen or MainScreen)
                {
                    user.OnSecondScreen = question == SecondScreen;
                    continue;
                }
                var state = Look(input, clientId, Path.GetFileName(command[0]));
                lock (answer)
                {
                    answer.Write(Answered);
                    answer.Write(question);
                    answer.Write(state is not null);
                    if (state is not null)
                    {
                        answer.Write(state.InputMode);
                        answer.Write(state.UnreadEvents);
                        answer.Write(state.OtherProgram);
                        answer.Write(state.BeforeCursor);
                        answer.Write(state.AfterCursor);
                    }
                    answer.Flush();
                }
            }
        }
        catch (IOException)
        {
            // The host has ended before it got the answer.
        }
        user.HostIsGone(); // before the job ends the client: until then Windows is busy closing that, and not this process
        return 1;
    }

    private static ConsoleState? Look(SafeFileHandle input, int clientId, string clientName)
    {
        using var output = Kernel32.OpenConsole("CONOUT$"); // every time anew, because a program can switch to another screen buffer
        if (!Kernel32.GetConsoleMode(input, out uint mode) || !Kernel32.GetNumberOfConsoleInputEvents(input, out int unread) || !Kernel32.GetConsoleScreenBufferInfo(output, out var info))
            return null;
        var processes = Kernel32.ConsoleProcesses();
        var cursor = info.Cursor;
        return processes.Length > 0 && Read(output, 0, cursor.X, cursor.Y) is { } before && Read(output, cursor.X, info.Size.X - cursor.X, cursor.Y) is { } after
            ? new(mode, unread, processes.Any(id => id != Environment.ProcessId && id != clientId && !IsClient(id, clientName)), before, after)
            : null;
    }

    private static string? Read(SafeFileHandle output, int column, int length, int row)
    {
        var text = new char[length];
        fixed (char* p = text)
            return length == 0 ? "" : Kernel32.ReadConsoleOutputCharacterW(output, p, length, new(column, row), out int read) ? new(text, 0, read) : null;
    }

    /// <summary>In some packages mysql.exe only starts mariadb.exe, or the other way round. Then two programs are the client.</summary>
    private static bool IsClient(int id, string clientName)
    {
        const uint queryLimitedInformation = 0x1000;
        using var process = Kernel32.OpenProcess(queryLimitedInformation, false, id);
        var name = new char[1024];
        int size = name.Length;
        fixed (char* p = name)
        {
            return !process.IsInvalid && Kernel32.QueryFullProcessImageNameW(process, 0, p, ref size)
                && new[] { clientName, "mysql.exe", "mariadb.exe" }.Contains(Path.GetFileName(new string(name, 0, size)), StringComparer.OrdinalIgnoreCase);
        }
    }
}
