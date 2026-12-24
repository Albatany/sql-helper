using System.Text;

namespace MySQLPromptAssistant.WindowsTerminal.TerminalOutput;

/// <summary>The conversation with the assistant, on the second screen of the terminal. The client's screen stays untouched.</summary>
public sealed class AssistantScreen(Action<string> write)
{
    private const int MaxLines = 1000;

    private readonly List<string> _lines = [];
    private int _columns, _rows, _scrolledUp;

    public bool IsOpen { get; private set; }

    public void Open(int columns, int rows)
    {
        IsOpen = true;
        Resize(columns, rows);
        write("\e[?1049h");
    }

    public void Close()
    {
        IsOpen = false;
        write("\e[?1049l");
    }

    public void Resize(int columns, int rows) => (_columns, _rows, _scrolledUp) = (Math.Max(1, columns), Math.Max(1, rows), 0);

    /// <summary>Adds lines at the end. Control characters become spaces: a model's comment must not steer the terminal.</summary>
    public void Print(string text)
    {
        if (text.Length == 0)
            return;
        _lines.AddRange(text.Split('\n').Select(line => string.Concat(line.Select(c => char.IsControl(c) ? ' ' : c))));
        _lines.RemoveRange(0, Math.Max(0, _lines.Count - MaxLines));
        _scrolledUp = 0;
    }

    public void Scroll(int rowsUp) => _scrolledUp = Math.Clamp(_scrolledUp + rowsUp, 0, Math.Max(0, Wrapped().Count - (_rows - 1)));

    /// <param name="input">Draws the line for the input, wherever the cursor is.</param>
    public void Draw(string input)
    {
        var (rows, top) = Visible();
        var screen = new StringBuilder("\e[?25l\e[H\e[J");
        for (int i = top; i < rows.Count && i - top < _rows - 1; i++)
        {
            // A continued line is written on without a jump. The terminal wraps it itself, and copying gives one line.
            if (i == top || !rows[i].Continues)
                screen.Append($"\e[{i - top + 1};1H");
            screen.Append(rows[i].Text);
        }
        write(screen.Append(InputRow(rows.Count - top)).Append(input).Append("\e[?25h").ToString());
    }

    /// <summary>The same after a key: only the line for the input, unless the user had scrolled away from it.</summary>
    public void DrawInput(string input)
    {
        if (_scrolledUp > 0)
        {
            _scrolledUp = 0;
            Draw(input);
            return;
        }
        var (rows, top) = Visible();
        write(InputRow(rows.Count - top) + input);
    }

    private string InputRow(int rowsAbove) => $"\e[{Math.Min(rowsAbove, _rows - 1) + 1};1H";

    private (List<(string Text, bool Continues)> Rows, int Top) Visible()
    {
        var rows = Wrapped();
        return (rows, Math.Max(0, rows.Count - (_rows - 1) - _scrolledUp));
    }

    private List<(string Text, bool Continues)> Wrapped()
    {
        var rows = new List<(string, bool)>();
        foreach (var line in _lines)
        {
            int start = 0, used = 0;
            for (int i = 0; i < line.Length; i++)
            {
                int width = Cells.Width(line[i]);
                if (used + width > _columns && i > start)
                {
                    rows.Add((line[start..i], start > 0));
                    (start, used) = (i, 0);
                }
                used += width;
            }
            rows.Add((line[start..], start > 0));
        }
        return rows;
    }
}
