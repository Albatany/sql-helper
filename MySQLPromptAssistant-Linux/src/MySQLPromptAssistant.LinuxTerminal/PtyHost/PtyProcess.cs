using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace MySQLPromptAssistant.LinuxTerminal.PtyHost;

public enum PtyEventKind { Output, State, Exited, StartFailed, HelperLost }

/// <param name="Data">Output bytes, or the text of a start failure.</param>
public sealed record PtyEvent(PtyEventKind Kind, byte[] Data, int ExitCode = 0, PtyState State = default);

/// <param name="LineEditorActive">The child has switched the terminal to character mode, as a line editor does while it waits.</param>
/// <param name="InputPending">Typed bytes are still waiting to be read by the child.</param>
public readonly record struct PtyState(bool LineEditorActive, bool InputPending);

/// <summary>A program on a pseudo-terminal, run by the native mysql-pty-host helper. The frame format is described in pty-host.c.</summary>
public sealed class PtyProcess : IDisposable
{
    private readonly Process _helper;
    private readonly BlockingCollection<byte[]> _outgoing = [];
    private readonly Action<PtyEvent> _onEvent;

    /// <param name="onEvent">Called on a reader thread. Blocking in it applies back-pressure to the child.</param>
    public PtyProcess(string helperPath, (ushort Rows, ushort Columns) size, string program, IEnumerable<string> arguments,
        Action<PtyEvent> onEvent, IReadOnlyDictionary<string, string>? environment = null)
    {
        _onEvent = onEvent;
        // stderr is redirected too: if any stream were inherited, Process would manage the terminal modes itself.
        var start = new ProcessStartInfo(helperPath, [size.Rows.ToString(), size.Columns.ToString(), program, .. arguments])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
            start.Environment[name] = value;
        _helper = Process.Start(start)!;
        _helper.ErrorDataReceived += (_, _) => { };
        _helper.BeginErrorReadLine();
        new Thread(ReadFrames) { IsBackground = true, Name = "pty-reader" }.Start();
        new Thread(WriteFrames) { IsBackground = true, Name = "pty-writer" }.Start();
    }

    public int HelperId => _helper.Id;

    public void Write(ReadOnlySpan<byte> input)
    {
        // Well below the helper's frame limit.
        for (; input.Length > 0; input = input[Math.Min(input.Length, 65536)..])
            Send('I', input[..Math.Min(input.Length, 65536)]);
    }

    public void Resize((ushort Rows, ushort Columns) size)
    {
        Span<byte> payload = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(payload, size.Rows);
        BinaryPrimitives.WriteUInt16BigEndian(payload[2..], size.Columns);
        Send('R', payload);
    }

    /// <summary>The answer arrives as a <see cref="PtyEventKind.State"/> event, after all earlier output.</summary>
    public void QueryState() => Send('Q', []);

    private void Send(char type, ReadOnlySpan<byte> payload)
    {
        var frame = new byte[5 + payload.Length];
        frame[0] = (byte)type;
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), payload.Length);
        payload.CopyTo(frame.AsSpan(5));
        if (!_outgoing.IsAddingCompleted)
            _outgoing.Add(frame);
    }

    /// <summary>Writing has its own thread, so a child that does not read its input can never block the caller.</summary>
    private void WriteFrames()
    {
        try
        {
            using var stream = _helper.StandardInput.BaseStream;
            foreach (var frame in _outgoing.GetConsumingEnumerable())
            {
                stream.Write(frame);
                stream.Flush();
            }
        }
        catch (IOException)
        {
            // The helper has exited; the reader reports it.
        }
    }

    private void ReadFrames()
    {
        bool finished = false;
        try
        {
            var stream = _helper.StandardOutput.BaseStream;
            var header = new byte[5];
            while (stream.ReadAtLeast(header, 5, throwOnEndOfStream: false) == 5)
            {
                var payload = new byte[BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1))];
                stream.ReadExactly(payload);
                PtyEvent? e = (char)header[0] switch
                {
                    'O' => new(PtyEventKind.Output, payload),
                    'T' => new(PtyEventKind.State, [], State: new((payload[0] & 1) != 0, (payload[0] & 2) != 0)),
                    'X' => new(PtyEventKind.Exited, [], payload[0]),
                    'E' => new(PtyEventKind.StartFailed, payload, 127),
                    _ => null,
                };
                finished |= e?.Kind is PtyEventKind.Exited or PtyEventKind.StartFailed;
                if (e is not null)
                    _onEvent(e);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
        if (!finished)
            _onEvent(new(PtyEventKind.HelperLost, []));
    }

    /// <summary>Closing the helper's input hangs up the terminal, which ends the child as closing a terminal window would.</summary>
    public void Dispose()
    {
        _outgoing.CompleteAdding();
        if (!_helper.WaitForExit(2000))
            _helper.Kill();
        _helper.Dispose();
    }
}
