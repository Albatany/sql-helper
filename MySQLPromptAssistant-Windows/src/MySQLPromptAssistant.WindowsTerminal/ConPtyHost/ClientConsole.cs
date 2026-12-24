using System.IO.Pipes;
using Microsoft.Win32.SafeHandles;
using MySQLPromptAssistant.WindowsTerminal.NativeMethods;
using MySQLPromptAssistant.WindowsTerminal.PromptDetection;

namespace MySQLPromptAssistant.WindowsTerminal.ConPtyHost;

public abstract record ClientEvent
{
    /// <summary>Text for the user's terminal.</summary>
    public sealed record Output(string Text) : ClientEvent;

    /// <summary>The last output has arrived.</summary>
    public sealed record OutputEnded : ClientEvent;

    /// <summary>The answer to <see cref="ClientConsole.Ask"/>. Null: something could not be found out.</summary>
    public sealed record Answer(int Question, ConsoleState? State) : ClientEvent;

    public sealed record Exited(int Code) : ClientEvent;

    public sealed record StartFailed(string Message) : ClientEvent;

    /// <summary>The helper ended without saying why. The client ends with it.</summary>
    public sealed record HelperLost : ClientEvent;
}

/// <summary>What the client needs to feel at home, and what the helper needs to clean up after a crash of this program.</summary>
/// <param name="Command">The client and its arguments.</param>
/// <param name="OtherProcesses">The programs in the user's console, such as the shell.</param>
public sealed record ClientStart(IReadOnlyList<string> Command, string Title, uint InputCodePage, uint OutputCodePage, uint InputMode, uint OutputMode, IReadOnlyList<int> OtherProcesses);

/// <summary>The client in a console of its own, and the helper that watches that console from inside.</summary>
public sealed class ClientConsole : IDisposable
{
    private readonly AnonymousPipeServerStream _questions = new(PipeDirection.Out, HandleInheritability.Inheritable), _answers = new(PipeDirection.In, HandleInheritability.Inheritable);
    private readonly BinaryWriter _ask;
    private readonly PseudoConsole _console;
    private readonly SafeProcessHandle _helper;
    private readonly Action<ClientEvent> _post;

    /// <param name="helper">The program, and its arguments, that calls <see cref="Helper.Run"/> with two more.</param>
    /// <param name="post">Gets the events, on several threads.</param>
    public ClientConsole(IReadOnlyList<string> helper, ClientStart start, int columns, int rows, Action<ClientEvent> post)
    {
        _post = post;
        _ask = new(_questions);
        _console = new(columns, rows, inheritCursor: true, text => post(text is null ? new ClientEvent.OutputEnded() : new ClientEvent.Output(text)));
        string questions = _questions.GetClientHandleAsString(), answers = _answers.GetClientHandleAsString();
        _helper = _console.Start([.. helper, questions, answers], start.Title, id => HelperId = id, nint.Parse(questions), nint.Parse(answers));
        _questions.DisposeLocalCopyOfClientHandle();
        _answers.DisposeLocalCopyOfClientHandle();
        Helper.SendStart(_ask, start);
        new Thread(ReadAnswers) { IsBackground = true, Name = "helper" }.Start();
        new Thread(CloseAfterHelper) { IsBackground = true, Name = "end of the helper" }.Start();
    }

    internal int HelperId { get; private set; }

    public void Write(string text) => _console.Write(text);

    public void Resize(int columns, int rows) => _console.Resize(columns, rows);

    /// <summary>Asks what the client's console looks like now.</summary>
    /// <param name="question">Comes back with the answer, so a late one is not taken for the next.</param>
    public void Ask(int question)
    {
        try
        {
            lock (_ask)
            {
                _ask.Write(question);
                _ask.Flush();
            }
        }
        catch (Exception x) when (x is IOException or ObjectDisposedException)
        {
            // The helper has just ended, and there will be an event about that.
        }
    }

    /// <summary>Tells the helper what it has to repair if this program is killed.</summary>
    public void UserSees(bool secondScreen) => Ask(secondScreen ? Helper.SecondScreen : Helper.MainScreen);

    private void ReadAnswers()
    {
        using var reader = new BinaryReader(_answers);
        ClientEvent e;
        do
        {
            try
            {
                e = Helper.ReadEvent(reader);
            }
            catch (Exception x) when (x is IOException or ObjectDisposedException)
            {
                e = new ClientEvent.HelperLost();
            }
            _post(e);
        }
        while (e is ClientEvent.Answer);
        Ask(Helper.Leave);
    }

    private void CloseAfterHelper()
    {
        _ = Kernel32.WaitForSingleObject(_helper, Kernel32.NoTimeout);
        _console.Dispose();
    }

    /// <summary>Ends the client if it is still running.</summary>
    public void Dispose()
    {
        Kernel32.TerminateProcess(_helper, 1);
        _questions.Dispose();
    }
}
