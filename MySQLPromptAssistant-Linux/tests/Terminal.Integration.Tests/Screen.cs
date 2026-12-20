using System.Text;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>A small terminal emulator, written independently of the application's own output tracker, so tests can check what the user sees.</summary>
public sealed class Screen(int rows, int columns)
{
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly List<char[]> _rows = [.. Enumerable.Range(0, rows).Select(_ => new char[columns])];
    private string _pending = "";
    private int _row, _column;
    private (int, int) _saved;

    public string CurrentRow => RowText(_row);
    public string[] Rows => [.. Enumerable.Range(0, rows).Select(RowText)];
    private string RowText(int row) => new string(_rows[row]).TrimEnd('\0').Replace('\0', ' ');

    public void Feed(byte[] data)
    {
        var chars = new char[data.Length + 1];
        _pending += new string(chars, 0, _decoder.GetChars(data, chars, false));
        int i = 0;
        while (i < _pending.Length)
        {
            char c = _pending[i];
            if (c != '\e')
            {
                Put(c);
                i++;
                continue;
            }
            int end = SequenceEnd(i);
            if (end < 0)
                break; // incomplete: wait for more
            Run(_pending[(i + 1)..end]);
            i = end;
        }
        _pending = _pending[i..];
    }

    private int SequenceEnd(int start)
    {
        if (start + 1 >= _pending.Length)
            return -1;
        if (_pending[start + 1] != '[')
            return start + 2;
        for (int i = start + 2; i < _pending.Length; i++)
        {
            if (_pending[i] is >= '@' and <= '~')
                return i + 1;
        }
        return -1;
    }

    private void Put(char c)
    {
        switch (c)
        {
            case '\r': _column = 0; break;
            case '\n': LineFeed(); break;
            case '\b': _column = Math.Max(0, Math.Min(_column, columns - 1) - 1); break;
            case >= ' ':
                if (_column == columns)
                {
                    _column = 0;
                    LineFeed();
                }
                _rows[_row][_column++] = c;
                break;
        }
    }

    private void LineFeed()
    {
        if (_row < rows - 1)
        {
            _row++;
            return;
        }
        _rows.RemoveAt(0);
        _rows.Add(new char[columns]);
    }

    private void Run(string sequence)
    {
        if (sequence[0] != '[')
        {
            if (sequence == "7")
                _saved = (_row, _column);
            else if (sequence == "8")
                (_row, _column) = _saved;
            return;
        }
        var parameters = sequence[1..^1].Split(';');
        int n = int.TryParse(parameters[0], out var v) ? v : 0;
        switch (sequence[^1])
        {
            case 'A': _row = Math.Max(0, _row - Math.Max(1, n)); break;
            case 'B': _row = Math.Min(rows - 1, _row + Math.Max(1, n)); break;
            case 'C': _column = Math.Min(columns - 1, _column + Math.Max(1, n)); break;
            case 'D': _column = Math.Max(0, _column - Math.Max(1, n)); break;
            case 'G': _column = Math.Max(1, n) - 1; break;
            case 'H':
                _row = Math.Max(1, n) - 1;
                _column = parameters.Length > 1 && int.TryParse(parameters[1], out var c) ? c - 1 : 0;
                break;
            case 'K': Array.Clear(_rows[_row], Math.Min(_column, columns - 1), columns - Math.Min(_column, columns - 1)); break;
            case 'J' when n == 2: _rows.ForEach(Array.Clear); break;
            case 'J':
                Array.Clear(_rows[_row], _column, columns - _column);
                _rows.Skip(_row + 1).ToList().ForEach(Array.Clear);
                break;
        }
    }
}
