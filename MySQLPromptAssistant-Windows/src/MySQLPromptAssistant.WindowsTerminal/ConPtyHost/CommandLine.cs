using System.Text;

namespace MySQLPromptAssistant.WindowsTerminal.ConPtyHost;

/// <summary>CreateProcess takes one string. This writes the arguments so that the program's own runtime splits them the same way again.</summary>
public static class CommandLine
{
    public static string Join(IEnumerable<string> arguments) => string.Join(' ', arguments.Select(Quote));

    /// <summary>https://learn.microsoft.com/en-us/cpp/c-language/parsing-c-command-line-arguments</summary>
    private static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0)
            return argument;
        var quoted = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in argument)
        {
            if (c == '"')
                quoted.Append('\\', backslashes + 1); // those before a quote are doubled, and the quote gets one of its own
            backslashes = c == '\\' ? backslashes + 1 : 0;
            quoted.Append(c);
        }
        return quoted.Append('\\', backslashes).Append('"').ToString();
    }
}
