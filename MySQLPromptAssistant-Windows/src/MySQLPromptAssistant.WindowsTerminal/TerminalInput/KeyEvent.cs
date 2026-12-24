namespace MySQLPromptAssistant.WindowsTerminal.TerminalInput;

/// <summary>One key going down or up, as the console reports it.</summary>
public readonly record struct KeyEvent(bool Down, ushort Repeat, ConsoleKey Key, ushort Scan, char Char, uint State)
{
    public const ConsoleKey ShiftKey = (ConsoleKey)0x10, CtrlKey = (ConsoleKey)0x11, AltKey = (ConsoleKey)0x12;
    private const ConsoleKey CapsLock = (ConsoleKey)0x14, NumLock = (ConsoleKey)0x90, ScrollLock = (ConsoleKey)0x91;

    public bool Ctrl => (State & 0xC) != 0;
    public bool Alt => (State & 0x3) != 0;

    /// <summary>What the event enters: a key does it when pressed, Alt when released after a code on the numeric keypad.</summary>
    public char Text => Down || Key == AltKey ? Char : '\0';

    public bool IsModifier => Key is ShiftKey or CtrlKey or AltKey or CapsLock or NumLock or ScrollLock or ConsoleKey.LeftWindows or ConsoleKey.RightWindows;
}
