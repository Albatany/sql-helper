using Microsoft.Win32.SafeHandles;
using MySQLPromptAssistant.WindowsTerminal.NativeMethods;

namespace MySQLPromptAssistant.WindowsTerminal.TerminalState;

/// <summary>
/// Repairs the user's console if the host was killed or has crashed: it may be on the second screen, and has the modes of the host.
/// The helper lives in another console, so it attaches to the user's through a program that is still there, usually the shell.
/// </summary>
internal sealed unsafe class UserConsoleRescue
{
    private const uint Synchronize = 0x100000;

    private readonly uint _inputMode, _outputMode;
    private readonly SafeProcessHandle _host;
    private readonly (int Id, SafeProcessHandle Process)[] _others;
    private readonly ManualResetEventSlim _hostIsGone = new(), _repaired = new();
    private bool _onSecondScreen;

    public UserConsoleRescue(int host, uint inputMode, uint outputMode, int[] others)
    {
        (_inputMode, _outputMode) = (inputMode, outputMode);
        _host = Kernel32.OpenProcess(Synchronize, false, host);
        _others = [.. others.Select(id => (id, Kernel32.OpenProcess(Synchronize, false, id)))]; // while a handle is open, no other process gets that number
    }

    public bool OnSecondScreen { set => Volatile.Write(ref _onSecondScreen, value); }

    /// <summary>
    /// At the end of the pipe from the host, if it has not said goodbye. The shell goes on when Windows has freed the last memory of the host,
    /// a few milliseconds later, and this has to be quicker.
    /// </summary>
    public void HostIsGone()
    {
        _hostIsGone.Set();
        Repair();
        _repaired.Set();
    }

    /// <summary>
    /// For the thread that Windows starts when the client's console closes. While it runs, FreeConsole and AttachConsole wait on every other
    /// thread, so if it comes before the other one is through, it has to do the work. Does nothing if the host is alive: that cleans up itself.
    /// </summary>
    public void ConsoleCloses()
    {
        if (_hostIsGone.Wait(2000) && !_repaired.Wait(100)) // Windows gives the thread 5 seconds
            Repair();
    }

    private void Repair()
    {
        Kernel32.FreeConsole();
        foreach (var (id, process) in _others)
        {
            if (Kernel32.WaitForSingleObject(process, 0) != Kernel32.TimedOut || !Kernel32.AttachConsole(id))
                continue;
            using var input = Kernel32.OpenConsole("CONIN$");
            using var output = Kernel32.OpenConsole("CONOUT$");
            // Too late: the shell may already read a line on the second screen, and the console of Windows 11 crashes when that goes away.
            // A shell that has set its own mode keeps the screen as it is.
            if (Kernel32.WaitForSingleObject(_host, 0) != Kernel32.TimedOut)
            {
                Thread.Sleep(20);
                if (!Kernel32.GetConsoleMode(output, out uint mode) || mode != (_outputMode | UserConsole.Sequences))
                    return;
            }
            string repair = (Interlocked.Exchange(ref _onSecondScreen, false) ? "\e[?1049l" : "") + "\e[?25h\e[m"; // on the main screen, 1049 would move the cursor
            fixed (char* p = repair)
                Kernel32.WriteConsoleW(output, p, repair.Length, out _, 0);
            Kernel32.SetConsoleMode(input, _inputMode);
            Kernel32.SetConsoleMode(output, _outputMode);
            return;
        }
    }
}
