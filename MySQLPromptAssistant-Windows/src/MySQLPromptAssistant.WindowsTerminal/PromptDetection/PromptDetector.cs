using System.Text.RegularExpressions;
using MySQLPromptAssistant.WindowsTerminal.TerminalInput;

namespace MySQLPromptAssistant.WindowsTerminal.PromptDetection;

public enum Refusal { None, OtherProgram, Busy, UnfinishedStatement, NotEmpty, UnknownPrompt }

/// <summary>What the helper sees in the client's console. The text is that of the cursor's row.</summary>
/// <param name="OtherProgram">A program that is not the client is attached to the console, for example one started with \!.</param>
public sealed record ConsoleState(uint InputMode, int UnreadEvents, bool OtherProgram, string BeforeCursor, string AfterCursor);

/// <summary>
/// Decides whether the client is at an empty primary prompt. Combines what the client's console shows with a record of
/// every key sent since the last Enter, because spaces and a moved cursor cannot be seen. Says no unless all of it agrees.
/// </summary>
public sealed partial class PromptDetector
{
    public static readonly string[] DefaultPatterns = [@"mysql> ", @"MariaDB \[[^\]]*\]> "];

    /// <summary>ENABLE_PROCESSED_INPUT, ENABLE_LINE_INPUT and ENABLE_ECHO_INPUT.</summary>
    private const uint ReadsALine = 0x7;

    private readonly List<Regex> _prompts;
    private readonly bool _mariaDb;
    private readonly bool _ctrlCClearsLine;
    private int _typed;
    private bool _unknownInput;
    private bool _awaitingPrompt = true;
    private ConsoleKey? _popup;

    /// <param name="extraPatterns">Regular expressions for customised prompts; each must match the whole prompt.</param>
    /// <param name="mariaDb">MariaDB's client leaves the input mode alone. MySQL's sets it only while it reads a line.</param>
    /// <param name="ctrlCClearsLine">True only for clients known to discard the input line on Ctrl+C.</param>
    public PromptDetector(IEnumerable<string> extraPatterns, bool mariaDb, bool ctrlCClearsLine)
    {
        (_mariaDb, _ctrlCClearsLine) = (mariaDb, ctrlCClearsLine);
        _prompts = [.. DefaultPatterns.Concat(extraPatterns).Select(p => new Regex($"^(?:{p})$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))];
        if (_prompts.Any(p => p.IsMatch("") || p.IsMatch("    -> ")))
            throw new ArgumentException("a prompt pattern must not match an empty line or the continuation prompt '    -> '");
    }

    [GeneratedRegex(@"^\s*(?:->|'>|"">|`>|/\*>) $")]
    private static partial Regex Continuation();

    /// <summary>Records a key on its way to the client. Keys typed while a query runs end up at the next prompt, so they count too.</summary>
    public void KeySent(KeyEvent key)
    {
        if (key.Text == '\0' && (!key.Down || key.IsModifier))
            return;
        switch (key.Text)
        {
            case '\r' when _popup is null or ConsoleKey.F7:
                StartLine();
                break;
            case '\r': // the answer to a question of the line editor; it changes the line
                _popup = null;
                break;
            case '\x03' when _ctrlCClearsLine:
                StartLine();
                break;
            case '\e' when key is { Key: ConsoleKey.Escape, Ctrl: false, Alt: false }:
                if (_popup is null)
                    (_typed, _unknownInput) = (0, false);
                _popup = null; // Esc closes a list or question first, and clears the line only without one
                break;
            case '\b':
                _typed = Math.Max(0, _typed - key.Repeat);
                break;
            case '\x7f':
                break; // Ctrl+Backspace deletes a word, so at least what was counted may still be there
            case >= ' ':
                _typed += key.Repeat;
                break;
            default: // cursor keys, history, Tab, control characters
                _unknownInput = true;
                if (key.Key is ConsoleKey.F2 or ConsoleKey.F4 or ConsoleKey.F7 or ConsoleKey.F9)
                    _popup = key.Key;
                break;
        }
    }

    private void StartLine()
    {
        (_typed, _unknownInput, _popup) = (0, false, null);
        _awaitingPrompt = true;
    }

    /// <summary>The cursor of the client's console has moved to another row. Until then, an Enter has not had its effect.</summary>
    public void RowLeft() => _awaitingPrompt = false;

    /// <summary>The assistant typed SQL: from now on the line counts as changed in an unknown way.</summary>
    public void SqlInserted() => _unknownInput = true;

    public Refusal Check(ConsoleState state)
    {
        if (state.OtherProgram)
            return Refusal.OtherProgram;
        bool reading = _mariaDb ? (state.InputMode & ReadsALine) == ReadsALine && state.BeforeCursor.Length > 0 : state.InputMode == ReadsALine;
        if (!reading || state.UnreadEvents > 0 || _awaitingPrompt)
            return Refusal.Busy;
        if (Continuation().IsMatch(state.BeforeCursor))
            return Refusal.UnfinishedStatement;
        if (_typed > 0 || _unknownInput || !string.IsNullOrWhiteSpace(state.AfterCursor))
            return Refusal.NotEmpty;
        return _prompts.Any(p => p.IsMatch(state.BeforeCursor)) ? Refusal.None : Refusal.UnknownPrompt;
    }
}
