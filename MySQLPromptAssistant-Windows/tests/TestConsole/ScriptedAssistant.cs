using MySQLPromptAssistant.PromptUi;
using MySQLPromptAssistant.WindowsTerminal;
using MySQLPromptAssistant.WindowsTerminal.TerminalState;

namespace TestConsole;

/// <summary>An assistant with fixed answers, so the host can be tested without a language engine and a database.</summary>
internal sealed class ScriptedAssistant : IAssistant
{
    private readonly List<string> _noticed = [];
    private int _edited;

    public string Prompt => "uji ~> ";

    /// <summary>Shows what the host has told the assistant since the last time.</summary>
    public string Opening()
    {
        var text = string.Join('\n', _noticed.Select(l => "terlihat: " + l).Append($"diubah: {_edited}"));
        _noticed.Clear();
        return text;
    }

    public string Say(string indonesian, string english) => indonesian;
    public void InsertedSqlEdited() => _edited++;

    public void ClientPrinted(string line)
    {
        if (line.StartsWith("ERROR ") || line == "Database changed")
            _noticed.Add(line);
    }

    public async Task<AssistantAction> SubmitAsync(string line, bool secret, CancellationToken cancel)
    {
        if (secret)
            return new($"panjang kunci: {line.Length}");
        var words = line.Split(' ');
        switch (words[0])
        {
            case "sql":
                return new("SELECT 1\n  ;", "SELECT 1 ;");
            case "catatan":
                return new("SELECT 1;\nCatatan: hanya contoh", "SELECT 1;");
            case "panjang":
                return new(LongSql, LongSql);
            case "aksara":
                return new("SELECT 'é中😀';", "SELECT 'é中😀';");
            case "kendali":
                return new("SELECT 1;", "SELECT 1;\r");
            case "lambat" or "lambat-teks":
                try
                {
                    await Task.Delay(int.Parse(words[1]), cancel);
                }
                catch (OperationCanceledException)
                {
                    return new("batal");
                }
                return words[0] == "lambat" ? new("SELECT 2;", "SELECT 2;") : new("sudah");
            case "rahasia":
                return new("butuh kunci", AskSecret: "Kunci: ");
            case "banyak":
                return new(string.Join('\n', Enumerable.Range(1, 60).Select(i => $"baris {i}")));
            case "kode":
                return new(Codes(line));
            case "hitung":
                return new($"jumlah: {words[1].Length}");
            case "tutup":
                return new("", Close: true);
            default:
                return new("jawaban: " + line);
        }
    }

    public static readonly string LongSql = "SELECT " + string.Join(", ", Enumerable.Range(1, 60).Select(i => $"{i} AS kolom_{i}")) + ";";

    /// <summary>Asks for two secrets and shows them as numbers, so the test can tell what was read.</summary>
    public static int AskSecrets()
    {
        using var console = new UserConsole();
        foreach (var question in new[] { "Sandi: ", "Kunci: " })
        {
            if (console.ReadSecret(question) is not { } secret)
            {
                console.Write("batal\r\n");
                return 3;
            }
            console.Write($"isi {Codes(secret)}\r\n");
        }
        return 0;
    }

    private static string Codes(string text) => string.Join(' ', text.Select(c => ((int)c).ToString("X4")));

    /// <summary>host [--mariadb] [--pola PATTERN] [--tombol LETTER] -- client arguments</summary>
    public static int RunHost(string[] arguments)
    {
        int split = Array.IndexOf(arguments, "--");
        string? Option(string name) => Array.IndexOf(arguments, name, 0, split) is >= 0 and var at ? arguments[at + 1] : null;
        bool mariaDb = arguments[..split].Contains("--mariadb");
        char letter = (Option("--tombol") ?? "G")[0];
        using var console = new UserConsole();
        var options = new HostOptions([Environment.ProcessPath!, "helper"], arguments[split + 1], arguments[(split + 2)..], (char)(letter - '@'), "Ctrl+" + letter,
            Option("--pola") is { } pattern ? [pattern] : [], mariaDb, CtrlCClearsLine: !mariaDb);
        return new TerminalHost(options, new ScriptedAssistant(), console).Run();
    }
}
