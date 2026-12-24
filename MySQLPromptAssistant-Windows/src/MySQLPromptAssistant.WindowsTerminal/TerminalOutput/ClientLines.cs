using System.Text;

namespace MySQLPromptAssistant.WindowsTerminal.TerminalOutput;

/// <summary>
/// Finds the lines that the client prints. A pseudoconsole sends a picture of the client's window: a long line arrives in
/// pieces with cursor movements between them, and a row can be painted twice. So this keeps a small copy of that window.
/// </summary>
public sealed class ClientLines
{
    /// <summary>Longer lines are cut: nothing that is looked for in them is that long, and a client can print megabytes in one.</summary>
    private const int MaxLineLength = 4000;

    /// <param name="Continues">The line began on an earlier row and wrapped.</param>
    /// <param name="Reported">For the first row of a line: its text when it was last reported.</param>
    private sealed record Row(char[] Cells)
    {
        public bool Continues { get; set; }
        public string? Reported { get; set; }
    }

    private const char NoCell = '\0'; // the second half of a wide character, or the gap where it did not fit

    private readonly List<Row> _rows = [];
    private readonly List<string> _known = [];
    private readonly StringBuilder _scrolledPart = new();
    private string? _scrolledPartReported;
    private int _columns, _x, _y;
    private bool _wrapPending, _otherScreen;

    public ClientLines(int columns, int rows) => Clear(columns, rows);

    /// <summary>A whole line, once, when it scrolls away or at the next <see cref="Report"/>.</summary>
    public event Action<string>? LinePrinted;

    /// <summary>The cursor has moved to another row, or the rows have moved up under it.</summary>
    public event Action? RowLeft;

    public void Write(char c)
    {
        if (_otherScreen)
            return;
        switch (c)
        {
            case '\r':
                MoveTo(_y, 0);
                return;
            case '\n':
                int column = _x;
                LineFeed();
                _x = column;
                return;
            case '\b':
                MoveTo(_y, _x - 1);
                return;
            case '\t':
                MoveTo(_y, (_x / 8 + 1) * 8);
                return;
            case < ' ' or '\x7f':
                return;
        }
        int width = Math.Min(Cells.Width(c), _columns);
        if (_wrapPending || _x + width > _columns)
        {
            if (!_wrapPending)
                _rows[_y].Cells[_x] = NoCell;
            LineFeed();
            _x = 0;
            _rows[_y].Continues = true;
        }
        else if (_x == 0)
        {
            _rows[_y].Continues = false;
        }
        _rows[_y].Cells[_x] = c;
        if (width == 2)
            _rows[_y].Cells[_x + 1] = NoCell;
        _x += width;
        _wrapPending = _x == _columns;
        if (_wrapPending)
            _x--;
    }

    /// <summary>A control sequence: ESC [ parameters final.</summary>
    public void Control(char final, string parameters)
    {
        if (final is 'h' or 'l' && parameters is "?1049" or "?1047" or "?47")
            _otherScreen = final == 'h'; // a full-screen program; the console brings the old picture back when it ends
        if (_otherScreen || parameters.Any(p => !char.IsAsciiDigit(p) && p != ';'))
            return;
        var numbers = parameters.Split(';').Select(p => int.TryParse(p, out int n) ? n : 0).ToArray();
        int first = numbers[0], count = Math.Max(1, first);
        switch (final)
        {
            case 'H' or 'f':
                MoveTo(first - 1, (numbers.Length > 1 ? numbers[1] : 1) - 1);
                break;
            case 'A':
                MoveTo(_y - count, _x);
                break;
            case 'B':
                MoveTo(_y + count, _x);
                break;
            case 'C':
                MoveTo(_y, _x + count);
                break;
            case 'D':
                MoveTo(_y, _x - count);
                break;
            case 'G':
                MoveTo(_y, count - 1);
                break;
            case 'd':
                MoveTo(count - 1, _x);
                break;
            case 'X':
                Erase(_y, _x, _x + count);
                break;
            case 'K':
                Erase(_y, first == 0 ? _x : 0, first == 1 ? _x + 1 : _columns);
                break;
            case 'J' when first is 0 or 1 or 2:
                Erase(_y, first == 0 ? _x : 0, first == 1 ? _x + 1 : _columns);
                for (int y = first == 0 ? _y + 1 : 0; y < (first == 1 ? _y : _rows.Count); y++)
                    Erase(y, 0, _columns);
                break;
            case 'L' or 'M':
                for (int i = 0; i < Math.Min(count, _rows.Count - _y); i++)
                {
                    _rows.RemoveAt(final == 'L' ? _rows.Count - 1 : _y);
                    _rows.Insert(final == 'L' ? _y : _rows.Count, NewRow());
                }
                break;
        }
    }

    /// <summary>Reports the lines in the window that are finished and new. The line with the cursor is not finished.</summary>
    public void Report()
    {
        int next;
        for (int y = 0; y < _rows.Count; y = next)
        {
            for (next = y + 1; next < _rows.Count && _rows[next].Continues;)
                next++;
            if (y > _y)
            {
                _rows[y].Reported = null; // left over from before; whatever is printed there next is new
                continue;
            }
            if (_y < next)
                continue;
            bool startsAbove = y == 0 && _scrolledPart.Length > 0;
            string text = Text((startsAbove ? _scrolledPart.ToString() : "") + string.Concat(_rows[y..next].Select(r => new string(r.Cells))));
            Announce(text, startsAbove ? _scrolledPartReported : _rows[y].Reported);
            if (startsAbove)
                _scrolledPartReported = text;
            else
                _rows[y].Reported = text;
        }
    }

    /// <summary>The user has sent a line to the client. What it prints from now on is news, even if it was seen before.</summary>
    public void NewCommand()
    {
        Report();
        _known.Clear();
    }

    /// <summary>The window has a new size. The console paints everything again, in rows of the new length.</summary>
    public void Resize(int columns, int rows)
    {
        Report();
        _known.AddRange(_rows.Select(r => r.Reported).Append(_scrolledPartReported).OfType<string>().Where(t => t.Length > 0));
        Clear(columns, rows);
    }

    private void Clear(int columns, int rows)
    {
        (_columns, _x, _y, _wrapPending) = (Math.Max(1, columns), 0, 0, false);
        _scrolledPart.Clear();
        _rows.Clear();
        for (int i = 0; i < Math.Max(1, rows); i++)
            _rows.Add(NewRow());
    }

    private Row NewRow()
    {
        var cells = new char[_columns];
        Array.Fill(cells, ' ');
        return new(cells);
    }

    private void MoveTo(int y, int x)
    {
        int before = _y;
        (_y, _x, _wrapPending) = (Math.Clamp(y, 0, _rows.Count - 1), Math.Clamp(x, 0, _columns - 1), false);
        if (_y != before)
            RowLeft?.Invoke();
    }

    private void LineFeed()
    {
        _wrapPending = false;
        if (_y < _rows.Count - 1)
            _y++;
        else
            ScrollUp();
        RowLeft?.Invoke();
    }

    private void ScrollUp()
    {
        var top = _rows[0];
        if (_scrolledPart.Length == 0)
            _scrolledPartReported = top.Reported;
        if (_scrolledPart.Length < MaxLineLength)
            _scrolledPart.Append(top.Cells);
        _rows.RemoveAt(0);
        _rows.Add(NewRow());
        if (_rows[0].Continues || _rows.Count == 1)
            return;
        Announce(Text(_scrolledPart.ToString()), _scrolledPartReported);
        _scrolledPart.Clear();
    }

    private void Erase(int y, int from, int to)
    {
        if (from < to)
            Array.Fill(_rows[y].Cells, ' ', from, Math.Min(to, _columns) - from);
        if (from == 0)
            _rows[y].Continues = false;
        _wrapPending = false;
    }

    private static string Text(string cells)
    {
        string text = cells.Replace("\0", "").TrimEnd();
        return text.Length <= MaxLineLength ? text : text[..MaxLineLength];
    }

    private void Announce(string text, string? reported)
    {
        if (text.Length > 0 && text != reported && !_known.Any(k => k.Contains(text)))
            LinePrinted?.Invoke(text);
    }
}
