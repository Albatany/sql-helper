using MySQLPromptAssistant.WindowsTerminal.TerminalInput;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>Key events as a keyboard makes them. Written as text, with names in braces: "abc{Left}{Ctrl+C}".</summary>
internal static class Keys
{
    private const uint LeftCtrl = 8, LeftAlt = 2, RightAlt = 1, Shift = 0x10, NumLockOn = 0x20, Enhanced = 0x100;

    public static IEnumerable<KeyEvent> Parse(string keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            string name = keys[i].ToString();
            if (keys[i] == '{')
            {
                int end = keys.IndexOf('}', i);
                (name, i) = (keys[(i + 1)..end], end);
            }
            foreach (var e in Press(name))
                yield return e;
        }
    }

    private static KeyEvent[] Press(string name)
    {
        KeyEvent Event(bool down, ConsoleKey key, char c, uint state) => new(down, 1, key, 1, c, state | NumLockOn);
        KeyEvent[] Stroke(ConsoleKey key, char c, uint state = 0) => [Event(true, key, c, state), Event(false, key, c, state)];
        if (name.StartsWith("Ctrl+") && name.Length == 6)
        {
            return [Event(true, KeyEvent.CtrlKey, '\0', LeftCtrl), .. Stroke((ConsoleKey)name[5], (char)(name[5] - '@'), LeftCtrl), Event(false, KeyEvent.CtrlKey, '\0', 0)];
        }
        return name switch
        {
            "Ctrl+Break" => [Event(true, KeyEvent.CtrlKey, '\0', LeftCtrl), .. Stroke((ConsoleKey)3, '\x03', LeftCtrl | Enhanced), Event(false, KeyEvent.CtrlKey, '\0', 0)],
            "Enter" => Stroke(ConsoleKey.Enter, '\r'),
            "Ctrl+Enter" => Stroke(ConsoleKey.Enter, '\n', LeftCtrl),
            "Esc" => Stroke(ConsoleKey.Escape, '\e'),
            "Alt+Esc" => Stroke(ConsoleKey.Escape, '\e', LeftAlt),
            "Back" => Stroke(ConsoleKey.Backspace, '\b'),
            "Ctrl+Back" => Stroke(ConsoleKey.Backspace, '\x7f', LeftCtrl),
            "Tab" => Stroke(ConsoleKey.Tab, '\t'),
            "Shift" => Stroke(KeyEvent.ShiftKey, '\0', Shift),
            "Ctrl" => Stroke(KeyEvent.CtrlKey, '\0', LeftCtrl),
            "CapsLock" => Stroke((ConsoleKey)0x14, '\0'),
            "Alt" => Stroke(KeyEvent.AltKey, '\0', LeftAlt),
            // AltGr is right Alt together with left Ctrl.
            "AltGr+Q" => [Event(true, KeyEvent.CtrlKey, '\0', LeftCtrl), Event(true, KeyEvent.AltKey, '\0', LeftCtrl | RightAlt | Enhanced),
                .. Stroke(ConsoleKey.Q, '@', LeftCtrl | RightAlt), Event(false, KeyEvent.CtrlKey, '\0', RightAlt), Event(false, KeyEvent.AltKey, '\0', Enhanced)],
            // Alt+130 on the numeric keypad: the character comes with the release of Alt.
            "Alt+130" => [Event(true, KeyEvent.AltKey, '\0', LeftAlt), .. Stroke(ConsoleKey.NumPad1, '\0', LeftAlt), .. Stroke(ConsoleKey.NumPad3, '\0', LeftAlt),
                .. Stroke(ConsoleKey.NumPad0, '\0', LeftAlt), Event(false, KeyEvent.AltKey, 'é', 0)],
            { Length: 1 } => Stroke(name[0] == ' ' ? ConsoleKey.Spacebar : char.IsAsciiLetterOrDigit(name[0]) ? (ConsoleKey)char.ToUpperInvariant(name[0]) : 0, name[0]),
            _ => Stroke(Enum.Parse<ConsoleKey>(name), '\0', Enhanced),
        };
    }
}
