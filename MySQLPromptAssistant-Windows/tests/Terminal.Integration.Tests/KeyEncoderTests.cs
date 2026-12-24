using MySQLPromptAssistant.WindowsTerminal.TerminalInput;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

public class KeyEncoderTests
{
    /// <summary>https://github.com/microsoft/terminal/blob/main/doc/specs/%234999%20-%20Improved%20keyboard%20handling%20in%20Conpty.md</summary>
    [Fact]
    public void Win32InputModeKeepsEveryDetail()
    {
        Assert.Equal("\e[71;34;7;1;8;1_", KeyEncoder.Win32(new(true, 1, ConsoleKey.G, 34, '\a', 8)));
        Assert.Equal("\e[71;34;7;0;40;1_", KeyEncoder.Win32(new(false, 1, ConsoleKey.G, 34, '\a', 40)));
        Assert.Equal("\e[0;0;20013;1;0;3_", KeyEncoder.Win32(new(true, 3, 0, 0, '中', 0)));
    }

    [Theory]
    [InlineData("SELECT 1;", "SELECT 1;")]
    [InlineData("é中", "é中")]
    [InlineData("{Enter}", "\r")]
    [InlineData("{Back}", "\x7f")]
    [InlineData("{Tab}", "\t")]
    [InlineData("{Esc}", "\e")]
    [InlineData("{Ctrl+C}", "\x03")]
    [InlineData("{Ctrl+U}", "\x15")]
    [InlineData("{UpArrow}{DownArrow}{RightArrow}{LeftArrow}", "\e[A\e[B\e[C\e[D")]
    [InlineData("{Home}{End}", "\e[H\e[F")]
    [InlineData("{Insert}{Delete}{PageUp}{PageDown}", "\e[2~\e[3~\e[5~\e[6~")]
    [InlineData("{F1}{F2}{F3}{F4}", "\eOP\eOQ\eOR\eOS")]
    [InlineData("{F5}{F6}{F7}{F8}{F9}{F10}{F11}{F12}", "\e[15~\e[17~\e[18~\e[19~\e[20~\e[21~\e[23~\e[24~")]
    [InlineData("{Shift}{Ctrl}{Alt}{CapsLock}", "")]
    [InlineData("{AltGr+Q}", "@")]
    [InlineData("{Alt+130}", "é")]
    public void ConsolesWithoutThatModeGetTerminalSequences(string keys, string expected) =>
        Assert.Equal(expected, string.Concat(Keys.Parse(keys).Select(KeyEncoder.Terminal)));

    [Fact]
    public void ModifiersOfCursorAndFunctionKeysAreKept()
    {
        Assert.Equal("\e[1;5D", KeyEncoder.Terminal(new(true, 1, ConsoleKey.LeftArrow, 0, '\0', 0x108)));
        Assert.Equal("\e[1;2H", KeyEncoder.Terminal(new(true, 1, ConsoleKey.Home, 0, '\0', 0x110)));
        Assert.Equal("\e[3;3~", KeyEncoder.Terminal(new(true, 1, ConsoleKey.Delete, 0, '\0', 0x102)));
        Assert.Equal("\e[1;2P", KeyEncoder.Terminal(new(true, 1, ConsoleKey.F1, 0, '\0', 0x10)));
        Assert.Equal("\ex", KeyEncoder.Terminal(new(true, 1, ConsoleKey.X, 0, 'x', 2)));
        Assert.Equal("aaa", KeyEncoder.Terminal(new(true, 3, ConsoleKey.A, 0, 'a', 0)));
    }
}
