namespace MySQLPromptAssistant.WindowsTerminal.TerminalOutput;

internal static class Cells
{
    /// <summary>
    /// How many cells a character takes. Both halves of a surrogate pair count one, together two, as for most emoji.
    /// shortcut: East Asian wide ranges only and one cell for combining marks, use the Unicode tables if a script needs more.
    /// </summary>
    public static int Width(char c) =>
        c is >= '\u1100' and <= '\u115F' or >= '\u2E80' and <= '\uA4CF' and not '\u303F' or >= '\uAC00' and <= '\uD7A3'
            or >= '\uF900' and <= '\uFAFF' or >= '\uFE30' and <= '\uFE6F' or >= '\uFF00' and <= '\uFF60' or >= '\uFFE0' and <= '\uFFE6' ? 2 : 1;
}
