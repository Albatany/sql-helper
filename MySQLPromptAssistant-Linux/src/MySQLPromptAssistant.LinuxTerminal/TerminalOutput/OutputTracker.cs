using System.Text;

namespace MySQLPromptAssistant.LinuxTerminal.TerminalOutput;

/// <summary>
/// Follows the client's output just closely enough to know the text of the line the cursor is on.
/// Anything it does not model, such as moving to another row, marks the line as uncertain until the next line starts.
/// </summary>
public sealed class OutputTracker
{
    private const int MaxLine = 8192;
    private enum Mode { Text, Escape, Control, OperatingSystem, OperatingSystemEscape, Charset }

    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _line = new();
    private readonly StringBuilder _parameters = new();
    private Mode _mode;
    private int _column;
    private (string Line, int Column, bool Uncertain) _mainScreen;

    /// <summary>Called with each finished line.</summary>
    public event Action<string>? LineCompleted;

    public string Line => _line.ToString();
    public bool Uncertain { get; private set; }

    /// <summary>A full-screen program such as an editor or pager is running.</summary>
    public bool AlternateScreen { get; private set; }

    public void Feed(ReadOnlySpan<byte> output)
    {
        Span<char> chars = stackalloc char[1024];
        while (output.Length > 0)
        {
            _decoder.Convert(output, chars, false, out int used, out int count, out _);
            output = output[used..];
            foreach (char c in chars[..count])
                Feed(c);
        }
    }

    private void Feed(char c)
    {
        switch (_mode)
        {
            case Mode.Text:
                Text(c);
                break;
            case Mode.Escape:
                _parameters.Clear();
                _mode = c switch { '[' => Mode.Control, ']' => Mode.OperatingSystem, '(' or ')' => Mode.Charset, _ => Mode.Text };
                Uncertain |= c is 'M' or 'D' or 'E' or 'c' or '8';
                break;
            case Mode.Control when c is >= '@' and <= '~':
                _mode = Mode.Text;
                Control(c, _parameters.ToString());
                break;
            case Mode.Control:
                if (_parameters.Length < 64)
                    _parameters.Append(c);
                break;
            case Mode.OperatingSystem:
                _mode = c switch { '\a' => Mode.Text, '\e' => Mode.OperatingSystemEscape, _ => _mode };
                break;
            default:
                _mode = Mode.Text;
                break;
        }
    }

    private void Text(char c)
    {
        switch (c)
        {
            case '\e':
                _mode = Mode.Escape;
                break;
            case '\n':
                LineCompleted?.Invoke(Line);
                NewLine();
                break;
            case '\r':
                _column = 0;
                break;
            case '\b':
                _column = Math.Max(0, _column - 1);
                break;
            case >= ' ' when _column < MaxLine:
                while (_line.Length < _column)
                    _line.Append(' ');
                if (_column < _line.Length)
                    _line[_column] = c;
                else
                    _line.Append(c);
                _column++;
                break;
        }
    }

    private void NewLine()
    {
        _line.Clear();
        _column = 0;
        Uncertain = false;
    }

    /// <summary>The terminal keeps the main screen while a full-screen program runs, and so does this class.</summary>
    private void SwitchScreen(bool alternate)
    {
        if (alternate == AlternateScreen)
            return;
        AlternateScreen = alternate;
        if (alternate)
        {
            _mainScreen = (Line, _column, Uncertain);
            return;
        }
        _line.Clear().Append(_mainScreen.Line);
        (_column, Uncertain) = (_mainScreen.Column, _mainScreen.Uncertain);
    }

    private void Control(char final, string parameters)
    {
        int number = int.TryParse(parameters, out var n) && n > 0 ? Math.Min(n, MaxLine) : 1;
        switch (final)
        {
            case 'G':
                _column = number - 1;
                break;
            case 'C':
                _column = Math.Min(_column + number, MaxLine);
                break;
            case 'D':
                _column = Math.Max(0, _column - number);
                break;
            case 'K' when parameters is "" or "0":
                _line.Length = Math.Min(_line.Length, _column);
                break;
            case 'H' when parameters is "" or "1;1" or "1":
                NewLine(); // Ctrl+L: home, clear, prompt
                break;
            case 'J':
                _line.Length = Math.Min(_line.Length, _column);
                break;
            case 'h' or 'l' when parameters is "?1049" or "?1047" or "?47":
                SwitchScreen(final == 'h');
                break;
            case 'm' or 'h' or 'l' or 'n' or 'q' or 't' or 'c' or 'u':
                break; // colours, modes and reports leave the text alone
            default:
                Uncertain = true;
                break;
        }
    }
}
