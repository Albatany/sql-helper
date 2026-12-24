using System.Text;

namespace MySQLPromptAssistant.WindowsTerminal.TerminalInput;

/// <summary>Key events as text for a pseudoconsole, or as bytes for the assistant's own input line.</summary>
public static class KeyEncoder
{
    /// <summary>"win32-input-mode": the whole event, so the client's console gets exactly what the user's console got.</summary>
    public static string Win32(KeyEvent key) =>
        $"\e[{(int)key.Key};{key.Scan};{(int)key.Char};{(key.Down ? 1 : 0)};{key.State};{key.Repeat}_";

    /// <summary>The sequences of an ordinary terminal, for consoles that have not asked for win32-input-mode (Windows 10).</summary>
    public static string Terminal(KeyEvent key)
    {
        string one = key.Text switch
        {
            '\0' => key.Down ? WithoutText(key) : "",
            '\b' => "\x7f",
            '\x7f' => "\b",
            var c => key is { Alt: true, Ctrl: false } ? $"\e{c}" : c.ToString(), // Ctrl and Alt together are AltGr
        };
        return key.Repeat == 1 ? one : string.Concat(Enumerable.Repeat(one, key.Repeat));
    }

    /// <summary>What <c>LineEditor</c> reads: the bytes of a Linux terminal. Esc is not among them, because there it starts a sequence.</summary>
    /// <param name="utf8">Keeps the first half of an emoji until the second one comes as the next key.</param>
    public static byte[] Editor(KeyEvent key, Encoder utf8)
    {
        char[] text = [.. Enumerable.Repeat(key.Text == '\b' ? '\x7f' : key.Text, key.Text is '\0' or '\e' ? 0 : key.Repeat)];
        var bytes = new byte[Encoding.UTF8.GetMaxByteCount(text.Length)];
        return bytes[..utf8.GetBytes(text, bytes, flush: false)];
    }

    private static string WithoutText(KeyEvent key)
    {
        string code = key.Key switch
        {
            ConsoleKey.UpArrow => "A",
            ConsoleKey.DownArrow => "B",
            ConsoleKey.RightArrow => "C",
            ConsoleKey.LeftArrow => "D",
            ConsoleKey.Home => "H",
            ConsoleKey.End => "F",
            >= ConsoleKey.F1 and <= ConsoleKey.F4 => ((char)('P' + (key.Key - ConsoleKey.F1))).ToString(),
            ConsoleKey.Insert => "2~",
            ConsoleKey.Delete => "3~",
            ConsoleKey.PageUp => "5~",
            ConsoleKey.PageDown => "6~",
            ConsoleKey.F5 => "15~",
            >= ConsoleKey.F6 and <= ConsoleKey.F10 => $"{17 + (key.Key - ConsoleKey.F6)}~",
            ConsoleKey.F11 => "23~",
            ConsoleKey.F12 => "24~",
            _ => "",
        };
        int modifiers = ((key.State & 0x10) != 0 ? 1 : 0) + (key.Alt ? 2 : 0) + (key.Ctrl ? 4 : 0);
        return (code, modifiers) switch
        {
            ("", _) => "",
            ([>= 'P' and <= 'S'], 0) => "\eO" + code,
            (_, 0) => "\e[" + code,
            ([_], _) => $"\e[1;{modifiers + 1}{code}",
            _ => $"\e[{code[..^1]};{modifiers + 1}~",
        };
    }
}
