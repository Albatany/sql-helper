using System.Text;

namespace MySQLPromptAssistant.PromptUi;

public enum EditorResult { Editing, Submitted, Cancelled }

/// <summary>The assistant's own one-line input. Deliberately small: typing, Backspace, Ctrl+U, Enter and Escape.</summary>
/// <param name="masked">For secrets: shows asterisks instead of the text.</param>
public sealed class LineEditor(string prompt, bool masked = false)
{
    private const int MaxLength = 2000;
    private enum Escape { None, Started, Sequence }

    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _text = new();
    private Escape _escape;

    public string Text => _text.ToString();
    public bool Masked => masked;

    /// <summary>An Escape byte arrived and nothing has followed it yet; if nothing does, it was the Escape key.</summary>
    public bool EscapePending => _escape == Escape.Started;

    /// <param name="used">Bytes consumed; anything after Enter or a cancel belongs to the caller.</param>
    public EditorResult Feed(ReadOnlySpan<byte> input, out int used)
    {
        Span<char> chars = stackalloc char[2];
        for (used = 0; used < input.Length;)
        {
            byte b = input[used++];
            if (_escape != Escape.None)
            {
                // Arrow keys and the like: ESC [ ... final, ESC O x, or ESC x.
                bool opens = _escape == Escape.Started && b is (byte)'[' or (byte)'O';
                bool ends = _escape == Escape.Sequence ? b is >= 0x40 and <= 0x7e : !opens;
                _escape = opens ? Escape.Sequence : ends ? Escape.None : _escape;
                continue;
            }
            switch (b)
            {
                case 0x1b:
                    _escape = Escape.Started;
                    break;
                case (byte)'\r' or (byte)'\n':
                    return EditorResult.Submitted;
                case 3 or 7:
                    return EditorResult.Cancelled;
                case 4 when _text.Length == 0:
                    return EditorResult.Cancelled;
                case 0x7f or 8:
                    if (_text.Length > 0)
                        _text.Length -= _text.Length > 1 && char.IsLowSurrogate(_text[^1]) ? 2 : 1;
                    break;
                case 0x15:
                    _text.Clear();
                    break;
                default:
                    int count = _decoder.GetChars([b == '\t' ? (byte)' ' : b], chars, false);
                    foreach (char c in chars[..count])
                    {
                        if (!char.IsControl(c) && _text.Length < MaxLength)
                            _text.Append(c);
                    }
                    break;
            }
        }
        return EditorResult.Editing;
    }

    /// <summary>Redraws the line. Long text shows its end, so the prompt never wraps to a second row.</summary>
    /// <remarks>shortcut: counts one cell per character, so wide (CJK) text can wrap; use wcwidth if that matters.</remarks>
    public string Render(int columns)
    {
        int room = Math.Max(1, columns - prompt.Length - 1);
        var text = masked ? new string('*', _text.Length) : Text;
        return "\r\e[K" + prompt + (text.Length <= room ? text : "<" + text[^(room - 1)..]);
    }
}
