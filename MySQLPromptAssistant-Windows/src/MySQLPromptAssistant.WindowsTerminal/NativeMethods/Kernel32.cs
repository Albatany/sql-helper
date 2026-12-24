using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

[assembly: DisableRuntimeMarshalling]

namespace MySQLPromptAssistant.WindowsTerminal.NativeMethods;

/// <summary>The Windows functions for consoles and processes that .NET does not offer.</summary>
internal static unsafe partial class Kernel32
{
    private const string Dll = "kernel32.dll";

    // ---- consoles ----

    public const uint ProcessedInput = 0x1, LineInput = 0x2, EchoInput = 0x4, WindowInput = 0x8, VirtualTerminalInput = 0x200;
    public const uint ProcessedOutput = 0x1, WrapAtEndOfLine = 0x2, VirtualTerminalProcessing = 0x4, DisableNewlineAutoReturn = 0x8;
    public const ushort KeyEventType = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct Coord(int x, int y)
    {
        public short X = (short)x, Y = (short)y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public short Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ScreenBufferInfo
    {
        public Coord Size, Cursor;
        public ushort Attributes;
        public Rect Window;
        public Coord MaximumWindow;
    }

    /// <summary>INPUT_RECORD with the fields of a key event.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 20)]
    public struct InputRecord
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(4)] public int Down;
        [FieldOffset(8)] public ushort Repeat;
        [FieldOffset(10)] public ushort Key;
        [FieldOffset(12)] public ushort Scan;
        [FieldOffset(14)] public char Char;
        [FieldOffset(16)] public uint State;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CharInfo
    {
        public char Char;
        public ushort Attributes;
    }

    /// <summary>The keyboard or the visible screen buffer of this process's console, even if the standard handles are redirected.</summary>
    public static SafeFileHandle OpenConsole(string name) => CreateFileW(name, 0xC0000000, 3, 0, 3, 0, 0);

    [LibraryImport(Dll, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetConsoleMode(SafeFileHandle console, out uint mode);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetConsoleMode(SafeFileHandle console, uint mode);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetConsoleScreenBufferInfo(SafeFileHandle console, out ScreenBufferInfo info);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetNumberOfConsoleInputEvents(SafeFileHandle console, out int count);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReadConsoleInputW(SafeFileHandle console, InputRecord* records, int count, out int read);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WriteConsoleW(SafeFileHandle console, char* text, int count, out int written, nint reserved);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReadConsoleOutputCharacterW(SafeFileHandle console, char* text, int count, Coord from, out int read);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReadConsoleOutputW(SafeFileHandle console, CharInfo* cells, Coord size, Coord from, ref Rect region);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WriteConsoleOutputW(SafeFileHandle console, CharInfo* cells, Coord size, Coord from, ref Rect region);

    [LibraryImport(Dll, SetLastError = true)]
    public static partial int GetConsoleProcessList(int* ids, int count);

    [LibraryImport(Dll, SetLastError = true)]
    public static partial int GetConsoleTitleW(char* title, int count);

    [LibraryImport(Dll, SetLastError = true)]
    public static partial uint GetConsoleCP();

    [LibraryImport(Dll, SetLastError = true)]
    public static partial uint GetConsoleOutputCP();

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetConsoleCP(uint codePage);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetConsoleOutputCP(uint codePage);

    /// <param name="handler">0: add means that this process and its children ignore Ctrl+C.</param>
    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetConsoleCtrlHandler(nint handler, [MarshalAs(UnmanagedType.Bool)] bool add);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AttachConsole(int processId);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FreeConsole();

    /// <summary>The processes attached to this process's console, including this one. Empty if the call fails.</summary>
    public static int[] ConsoleProcesses()
    {
        var ids = new int[64];
        while (true)
        {
            int count;
            fixed (int* p = ids)
                count = GetConsoleProcessList(p, ids.Length);
            if (count <= ids.Length)
                return ids[..count];
            ids = new int[count + 16];
        }
    }

    // ---- pseudoconsoles ----

    [LibraryImport(Dll)]
    public static partial int CreatePseudoConsole(Coord size, SafePipeHandle input, SafePipeHandle output, uint flags, out SafePseudoConsoleHandle console);

    [LibraryImport(Dll)]
    public static partial int ResizePseudoConsole(SafePseudoConsoleHandle console, Coord size);

    [LibraryImport(Dll)]
    public static partial void ClosePseudoConsole(nint console);

    // ---- processes ----

    public const int NoTimeout = -1, TimedOut = 258;

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public char* Reserved, Desktop, Title;
        public int X, Y, Width, Height, BufferWidth, BufferHeight, FillAttribute, Flags;
        public short ShowWindow, Reserved2Size;
        public byte* Reserved2;
        public nint Input, Output, Error;
        public nint Attributes; // STARTUPINFOEX
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public int ProcessId, ThreadId;
    }

    [LibraryImport(Dll, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessW(string application, char* commandLine, nint processSecurity, nint threadSecurity,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, nint environment, string? directory, StartupInfo* startup, out ProcessInformation process);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateProcThreadAttribute(nint list, uint flags, nint attribute, nint value, nint size, nint previous, nint returned);

    [LibraryImport(Dll)]
    private static partial void DeleteProcThreadAttributeList(nint list);

    [LibraryImport(Dll, SetLastError = true)]
    private static partial int ResumeThread(nint thread);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport(Dll, SetLastError = true)]
    public static partial int WaitForSingleObject(SafeProcessHandle process, int milliseconds);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetExitCodeProcess(SafeProcessHandle process, out int code);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool TerminateProcess(SafeProcessHandle process, int code);

    [LibraryImport(Dll, SetLastError = true)]
    public static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, char* name, ref int size);

    /// <summary>For CreateProcess: the program reports its crashes as usual, whatever this process does.</summary>
    public const uint DefaultErrorMode = 0x4000000;

    /// <summary>Starts a program.</summary>
    /// <param name="console">The pseudoconsole to run in. Null: the console of this process, unless the flags say something else.</param>
    /// <param name="inherited">The only handles that it gets from this process.</param>
    /// <param name="beforeItRuns">Called with the process and its id before the first instruction.</param>
    public static SafeProcessHandle CreateProcess(IReadOnlyList<string> command, uint flags = 0, string? title = null, SafePseudoConsoleHandle? console = null,
        ReadOnlySpan<nint> inherited = default, Action<SafeProcessHandle, int>? beforeItRuns = null)
    {
        const nint pseudoConsoleAttribute = 0x20016, handleListAttribute = 0x20002;
        const uint suspended = 0x4, unicodeEnvironment = 0x400, extendedStartupInfo = 0x80000;
        const int useStandardHandles = 0x100;
        nint size = 0;
        InitializeProcThreadAttributeList(0, 2, 0, ref size);
        nint attributes = Marshal.AllocHGlobal(size);
        bool initialized = false, consoleHeld = false;
        ProcessInformation created;
        try
        {
            fixed (nint* handles = inherited)
            fixed (char* titleText = title)
            fixed (char* line = (ConPtyHost.CommandLine.Join(command) + "\0").ToCharArray()) // a copy, because CreateProcessW may write into it
            {
                initialized = InitializeProcThreadAttributeList(attributes, 2, 0, ref size);
                console?.DangerousAddRef(ref consoleHeld);
                // In a new console the standard handles stay empty, so the program opens those of the console. Otherwise it would get this
                // program's own, and a redirected output would go past the console: https://github.com/microsoft/terminal/issues/11276
                var startup = new StartupInfo { Size = sizeof(StartupInfo), Title = titleText, Attributes = attributes, Flags = inherited.Length > 0 || console is not null ? useStandardHandles : 0 };
                if (!initialized
                    || console is not null && !UpdateProcThreadAttribute(attributes, 0, pseudoConsoleAttribute, console.DangerousGetHandle(), nint.Size, 0, 0)
                    || inherited.Length > 0 && !UpdateProcThreadAttribute(attributes, 0, handleListAttribute, (nint)handles, inherited.Length * nint.Size, 0, 0)
                    || !CreateProcessW(command[0], line, 0, 0, inherited.Length > 0, flags | suspended | unicodeEnvironment | extendedStartupInfo, 0, null, &startup, out created))
                    throw new Win32Exception();
            }
        }
        finally
        {
            if (initialized)
                DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(attributes);
            if (consoleHeld)
                console!.DangerousRelease();
        }
        var process = new SafeProcessHandle(created.Process, ownsHandle: true);
        beforeItRuns?.Invoke(process, created.ProcessId);
        ResumeThread(created.Thread);
        CloseHandle(created.Thread);
        return process;
    }

    // ---- job objects ----

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits // JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcesses;
        public nint Affinity;
        public uint Priority, Scheduling;
        public fixed ulong IoCounters[6];
        public nint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [LibraryImport(Dll, SetLastError = true)]
    private static partial SafeFileHandle CreateJobObjectW(nint security, nint name);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(SafeFileHandle job, int kind, JobLimits* limits, int size);

    [LibraryImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    /// <summary>A job that ends its process when the last handle to the job closes. Programs that this process starts are not in the job.</summary>
    public static SafeFileHandle CreateKillOnCloseJob()
    {
        const int extendedLimitInformation = 9;
        const uint silentBreakawayOk = 0x1000, killOnJobClose = 0x2000;
        var job = CreateJobObjectW(0, 0);
        var limits = new JobLimits { Flags = killOnJobClose | silentBreakawayOk };
        if (job.IsInvalid || !SetInformationJobObject(job, extendedLimitInformation, &limits, sizeof(JobLimits)))
            throw new Win32Exception();
        return job;
    }
}

internal sealed class SafePseudoConsoleHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    protected override bool ReleaseHandle()
    {
        Kernel32.ClosePseudoConsole(handle);
        return true;
    }
}
