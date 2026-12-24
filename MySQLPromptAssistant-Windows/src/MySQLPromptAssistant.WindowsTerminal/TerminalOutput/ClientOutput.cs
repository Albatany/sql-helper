using System.Text;

namespace MySQLPromptAssistant.WindowsTerminal.TerminalOutput;

/// <summary>
/// The output of the client's console on its way to the user's. Everything passes unchanged, except what the client's
/// console says to the program that hosts it: that is answered here.
/// </summary>
/// <param name="cursor">Where the cursor of the user's console is, counted from 1.</param>
public sealed class ClientOutput(ClientLines lines, Action<string> show, Action<string> reply, Func<(int Row, int Column)> cursor)
{
    private enum State { Text, Escape, Intermediate, Sequence, String }

    private readonly StringBuilder _ready = new(), _sequence = new();
    private State _state;

    /// <summary>The client's console wants whole key events (win32-input-mode) instead of terminal sequences.</summary>
    public bool Win32Input { get; private set; }

    public void Feed(string output)
    {
        foreach (char c in output)
            Feed(c);
        Show();
    }

    private void Feed(char c)
    {
        if (c == '\e')
        {
            _ready.Append(_sequence);
            _sequence.Clear().Append(c);
            _state = State.Escape;
            return;
        }
        switch (_state)
        {
            case State.Text:
                _ready.Append(c);
                lines.Write(c);
                break;
            case State.String: // a title and the like, up to BEL or ESC \
                _ready.Append(c);
                if (c == '\a')
                    _state = State.Text;
                break;
            case State.Escape when c == '[':
                _sequence.Append(c);
                _state = State.Sequence;
                break;
            case State.Escape when c is ']' or 'P' or '_' or '^' or 'X':
                Pass(c, State.String);
                break;
            case State.Escape or State.Intermediate when c is >= ' ' and <= '/':
                _sequence.Append(c);
                _state = State.Intermediate;
                break;
            case State.Sequence when c is >= ' ' and <= '?':
                _sequence.Append(c);
                break;
            case State.Sequence when c is >= '@' and <= '~':
                string parameters = _sequence.ToString(2, _sequence.Length - 2);
                if (IsForUs(c, parameters))
                {
                    _sequence.Clear();
                    _state = State.Text;
                    break;
                }
                lines.Control(c, parameters);
                Pass(c, State.Text);
                break;
            default:
                Pass(c, State.Text);
                break;
        }
    }

    private void Pass(char c, State next)
    {
        _ready.Append(_sequence).Append(c);
        _sequence.Clear();
        _state = next;
    }

    private bool IsForUs(char final, string parameters)
    {
        switch (parameters, final)
        {
            case ("?9001", 'h' or 'l'):
                Win32Input = final == 'h';
                return true;
            case ("?1004", 'h' or 'l'): // reports of the focus: nothing the client needs
            case ("1", 't'): // "show the window"
                return true;
            case ("6", 'n'):
                Show();
                var (row, column) = cursor();
                reply($"\e[{row};{column}R");
                return true;
            case ("", 'c'):
                reply("\e[?61c");
                return true;
            default:
                return false;
        }
    }

    private void Show()
    {
        if (_ready.Length == 0)
            return;
        show(_ready.ToString());
        _ready.Clear();
    }
}
