using System.Text.RegularExpressions;
using MySQLPromptAssistant.LinuxTerminal.PtyHost;
using MySQLPromptAssistant.LinuxTerminal.TerminalOutput;

namespace MySQLPromptAssistant.LinuxTerminal.PromptDetection;

public enum Refusal { None, Busy, UnfinishedStatement, NotEmpty, UnknownPrompt }

/// <summary>
/// Decides whether the client is at an empty primary prompt. The client's input buffer cannot be read, so this combines
/// four signals and says no unless all agree: the text of the current line, every key sent since the last Enter,
/// whether the client's line editor is active, and whether it has read all input.
/// </summary>
public sealed partial class PromptDetector
{
    public static readonly string[] DefaultPatterns = [@"mysql> ", @"MariaDB \[[^\]]*\]> "];

    private readonly List<Regex> _prompts;
    private readonly bool _ctrlCClearsLine;
    private int _typed;
    private bool _unknownInput;
    private bool _awaitingPrompt = true;

    public OutputTracker Output { get; } = new();

    /// <param name="extraPatterns">Regular expressions for customised prompts; each must match the whole prompt.</param>
    /// <param name="ctrlCClearsLine">True only for clients known to discard the input line on Ctrl+C.</param>
    public PromptDetector(IEnumerable<string> extraPatterns, bool ctrlCClearsLine)
    {
        _ctrlCClearsLine = ctrlCClearsLine;
        _prompts = [.. DefaultPatterns.Concat(extraPatterns).Select(p => new Regex($"^(?:{p})$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))];
        if (_prompts.Any(p => p.IsMatch("") || p.IsMatch("    -> ")))
            throw new ArgumentException("a prompt pattern must not match an empty line or the continuation prompt '    -> '");
        Output.LineCompleted += _ => _awaitingPrompt = false;
    }

    [GeneratedRegex(@"^\s*(?:->|'>|"">|`>|/\*>) $")]
    private static partial Regex Continuation();

    /// <summary>Records keys on their way to the client. Keys typed while a query runs end up in the next prompt, so they count too.</summary>
    public void KeysSent(ReadOnlySpan<byte> keys)
    {
        // An editor or pager reads these. Any left over for the client would show up after its prompt.
        if (Output.AlternateScreen)
            return;
        foreach (byte key in keys)
        {
            switch (key)
            {
                case (byte)'\r' or (byte)'\n':
                    StartLine();
                    break;
                case 3:
                    if (_ctrlCClearsLine)
                        StartLine();
                    else
                        _unknownInput = true;
                    break;
                case 0x7f or 8:
                    _typed = Math.Max(0, _typed - 1);
                    break;
                case 0x0c when !_awaitingPrompt:
                    break; // Ctrl+L redraws the line and keeps its contents
                case >= 0x20 and < 0x7f:
                    _typed++;
                    break;
                default:
                    _unknownInput = true; // arrows, history, completion, pasted UTF-8
                    break;
            }
        }
    }

    private void StartLine()
    {
        _typed = 0;
        _unknownInput = false;
        _awaitingPrompt = true;
    }

    /// <summary>The assistant typed SQL: from now on the line counts as changed in an unknown way.</summary>
    public void SqlInserted() => _unknownInput = true;

    public Refusal Check(PtyState state)
    {
        if (!state.LineEditorActive || state.InputPending || _awaitingPrompt || Output.AlternateScreen)
            return Refusal.Busy;
        if (Continuation().IsMatch(Output.Line))
            return Refusal.UnfinishedStatement;
        if (_typed > 0 || _unknownInput)
            return Refusal.NotEmpty;
        if (Output.Uncertain || !_prompts.Any(p => p.IsMatch(Output.Line)))
            return Refusal.UnknownPrompt;
        return Refusal.None;
    }
}
