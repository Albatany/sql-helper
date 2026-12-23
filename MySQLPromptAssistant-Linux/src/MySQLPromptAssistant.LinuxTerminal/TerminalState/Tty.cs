using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace MySQLPromptAssistant.LinuxTerminal.TerminalState;

/// <summary>
/// The user's terminal, through libc. System.Console is avoided on purpose: it changes terminal modes by itself
/// and reads stdin through its own line editor.
/// </summary>
public sealed class Tty : IDisposable
{
    private const int StdIn = 0, StdOut = 1, TCSADRAIN = 1, EINTR = 4, SIGTSTP = 20;
    private const ulong TIOCGWINSZ = 0x5413;
    private const int TermiosSize = 256; // larger than struct termios on any architecture; the contents stay opaque

    [DllImport("libc.so.6")] private static extern int isatty(int fd);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int tcgetattr(int fd, byte[] termios);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int tcsetattr(int fd, int when, byte[] termios);
    [DllImport("libc.so.6")] private static extern void cfmakeraw(byte[] termios);
    [DllImport("libc.so.6", SetLastError = true)] private static extern nint read(int fd, byte[] buffer, nint count);
    [DllImport("libc.so.6", SetLastError = true)] private static extern nint write(int fd, ref byte buffer, nint count);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int ioctl(int fd, ulong request, ushort[] size);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int kill(int pid, int signal);

    private readonly byte[] _original = new byte[TermiosSize];
    private volatile bool _raw;

    public static bool IsInteractive => isatty(StdIn) == 1 && isatty(StdOut) == 1;

    public Tty() => Check(tcgetattr(StdIn, _original));

    public void EnterRaw()
    {
        var raw = (byte[])_original.Clone();
        cfmakeraw(raw);
        _raw = true;
        Check(tcsetattr(StdIn, TCSADRAIN, raw));
    }

    public void Restore()
    {
        if (!_raw)
            return;
        _raw = false;
        tcsetattr(StdIn, TCSADRAIN, _original);
    }

    public void Dispose() => Restore();

    public (ushort Rows, ushort Columns) Size()
    {
        var size = new ushort[4];
        return ioctl(StdOut, TIOCGWINSZ, size) == 0 && size[0] > 0 && size[1] > 0 ? (size[0], size[1]) : ((ushort)24, (ushort)80);
    }

    /// <summary>Returns an empty array at end of input.</summary>
    public static byte[] Read()
    {
        var buffer = new byte[4096];
        while (true)
        {
            nint n = read(StdIn, buffer, buffer.Length);
            if (n > 0)
                return buffer[..(int)n];
            if (n == 0 || Marshal.GetLastPInvokeError() != EINTR)
                return [];
        }
    }

    public static void Write(string text) => Write(Encoding.UTF8.GetBytes(text));

    public static void Write(ReadOnlySpan<byte> data)
    {
        while (data.Length > 0)
        {
            nint n = write(StdOut, ref MemoryMarshal.GetReference(data), data.Length);
            if (n >= 0)
                data = data[(int)n..];
            else if (Marshal.GetLastPInvokeError() != EINTR)
                throw new IOException("the terminal is no longer available");
        }
    }

    /// <summary>Stops this process group like Ctrl+Z in a shell, and returns when it is resumed with fg.</summary>
    public void Suspend()
    {
        Restore();
        kill(0, SIGTSTP);
        // The signal may reach another thread first; do not touch the terminal again before the process has stopped.
        // Without a job-control shell the signal is ignored and this is only a short pause.
        Thread.Sleep(100);
        EnterRaw();
    }

    /// <summary>Reads a secret, echoing only asterisks. Null when the user cancels with Ctrl+C or Ctrl+D.</summary>
    public string? ReadSecret(string prompt)
    {
        EnterRaw(); // before the question: the terminal must not echo what is typed once it can be seen
        try
        {
            Write(prompt);
            var bytes = new List<byte>();
            while (true)
            {
                var input = Read();
                if (input.Length == 0)
                    return null;
                foreach (byte b in input)
                {
                    switch (b)
                    {
                        case (byte)'\r' or (byte)'\n':
                            return Encoding.UTF8.GetString([.. bytes]);
                        case 3 or 4:
                            return null;
                        case 0x7f or 8:
                            if (bytes.Count == 0)
                                break;
                            while (bytes.Count > 1 && (bytes[^1] & 0xC0) == 0x80)
                                bytes.RemoveAt(bytes.Count - 1);
                            bytes.RemoveAt(bytes.Count - 1);
                            Write("\b \b");
                            break;
                        case >= 0x20:
                            bytes.Add(b);
                            if ((b & 0xC0) != 0x80)
                                Write("*");
                            break;
                    }
                }
            }
        }
        finally
        {
            Restore();
            Write("\n");
        }
    }

    private static void Check(int result)
    {
        if (result != 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }
}
