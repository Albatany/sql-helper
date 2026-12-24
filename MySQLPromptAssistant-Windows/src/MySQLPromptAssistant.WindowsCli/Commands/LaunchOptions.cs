using System.Text.RegularExpressions;
using MySQLPromptAssistant.Core;
using MySQLPromptAssistant.Database.Connection;
using MySQLPromptAssistant.PromptUi;
using MySQLPromptAssistant.WindowsCli.Configuration;

namespace MySQLPromptAssistant.WindowsCli.Commands;

public sealed partial record LaunchOptions(ConnectionSettings Connection, string? Database, string? MysqlPath, char Shortcut, string ShortcutName,
    IReadOnlyList<string> PromptPatterns, IReadOnlyDictionary<string, string> Synonyms, string? Mode, AiOptions Ai, IReadOnlyList<string>? ClientArguments)
{
    public static readonly Wording Usage = new("""
        MySQL Prompt Assistant - menulis SQL dari bahasa Indonesia ke klien mysql yang asli

        Pemakaian:
          MySQLPromptAssistant launch [opsi] [-- argumen untuk klien mysql]
          MySQLPromptAssistant --help | --version

        Opsi:
          --mysql-path PATH       mysql.exe atau mariadb.exe (bawaan: dicari di PATH dan folder yang biasa)
          --db-host HOST          server (bawaan: 127.0.0.1)
          --db-port PORT          port (bawaan: 3306)
          --db-user USER          nama pengguna (bawaan: pengguna Windows saat ini)
          --db-name DATABASE      database yang skemanya dibaca asisten
          --mode MODE             mode awal: nlp (bawaan), openai, gemini, claude, custom, ollama
          --tls-mode MODE         Disabled, Preferred (bawaan), Required, VerifyCA, VerifyFull; berlaku juga untuk klien
          --tls-ca PATH           sertifikat CA
          --shortcut KEY          tombol pembuka asisten (bawaan: ctrl-g)
          --prompt-pattern REGEX  pola untuk prompt mysql yang diubah; boleh diulang

        Argumen setelah -- diteruskan apa adanya ke klien mysql. Tanpa itu, klien dijalankan dengan opsi koneksi di atas
        dan meminta kata sandinya sendiri. Kata sandi dan API key tidak boleh ditulis di baris perintah.
        """, """
        MySQL Prompt Assistant - writes SQL from plain English or Indonesian into the real mysql client

        Usage:
          MySQLPromptAssistant launch [options] [-- arguments for the mysql client]
          MySQLPromptAssistant --help | --version

        Options:
          --mysql-path PATH       mysql.exe or mariadb.exe (default: found in PATH and the usual folders)
          --db-host HOST          the server (default: 127.0.0.1)
          --db-port PORT          the port (default: 3306)
          --db-user USER          the user name (default: the current Windows user)
          --db-name DATABASE      the database whose schema the assistant reads
          --mode MODE             the mode to start in: nlp (default), openai, gemini, claude, custom, ollama
          --tls-mode MODE         Disabled, Preferred (default), Required, VerifyCA, VerifyFull; for the client too
          --tls-ca PATH           a CA certificate
          --shortcut KEY          the key that opens the assistant (default: ctrl-g)
          --prompt-pattern REGEX  a pattern for a changed mysql prompt; may be repeated

        Arguments after -- go to the mysql client as they are. Without them the client starts with the connection options
        above and asks for its own password. Never write a password or an API key on the command line.
        """);

    public static LaunchOptions Parse(IReadOnlyList<string> args, AppConfig config)
    {
        var values = new Dictionary<string, string>();
        var patterns = new List<string>(config.PromptPatterns ?? []);
        List<string>? client = null;
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] == "--")
            {
                client = [.. args.Skip(i + 1)];
                break;
            }
            var (name, value) = args[i].IndexOf('=') is > 0 and var eq ? (args[i][..eq], args[i][(eq + 1)..]) : (args[i], null);
            if (name is not ("--mysql-path" or "--db-host" or "--db-port" or "--db-user" or "--db-name" or "--tls-mode" or "--tls-ca" or "--shortcut" or "--prompt-pattern" or "--mode"))
            {
                throw name.Contains("password") || name.Contains("key") || ClientPassword().IsMatch(args[i]) ? SecretOnCommandLine()
                    : new UsageException($"Opsi '{name}' tidak dikenal. Lihat MySQLPromptAssistant --help.", $"There is no option '{name}'. See MySQLPromptAssistant --help.");
            }
            value ??= i + 1 < args.Count && args[i + 1] != "--" ? args[++i] : throw new UsageException($"Nilai untuk {name} belum ditulis.", $"The value for {name} is missing.");
            if (name == "--prompt-pattern")
                patterns.Add(value);
            else
                values[name] = value;
        }
        if (client?.Any(ClientPassword().IsMatch) == true)
            throw SecretOnCommandLine();

        string? Value(string name, string? fallback) => values.GetValueOrDefault(name, fallback!);
        var port = config.Port ?? 3306;
        if (values.TryGetValue("--db-port", out var text) && (!uint.TryParse(text, out port) || port is 0 or > 65535))
            throw new UsageException($"Port '{text}' tidak valid.", $"'{text}' is not a valid port.");
        var tls = Value("--tls-mode", config.TlsMode) ?? "Preferred";
        if (!ConnectionSettings.TlsModes.Contains(tls, StringComparer.OrdinalIgnoreCase))
        {
            var modes = string.Join(", ", ConnectionSettings.TlsModes);
            throw new UsageException($"Mode TLS '{tls}' tidak dikenal. Pilihan: {modes}.", $"There is no TLS mode '{tls}'. Choose one of: {modes}.");
        }
        var (key, keyName) = ParseShortcut(Value("--shortcut", config.Shortcut) ?? "ctrl-g");

        return new(
            new(Value("--db-host", config.Host) ?? "127.0.0.1", port, Value("--db-user", config.User) ?? Environment.UserName,
                TlsMode: tls, TlsCa: Value("--tls-ca", config.TlsCa)),
            Value("--db-name", config.Database), Value("--mysql-path", config.MysqlPath), key, keyName, patterns,
            config.Synonyms ?? [], Value("--mode", config.Mode), new(config.Models ?? [], config.CustomUrl), client is { Count: > 0 } ? client : null);
    }

    /// <summary>
    /// The clients take off prefixes such as --loose-, and accept several short options in one word. -D, -e, -h, -P, -S, -u and -# take
    /// the rest of the word as their value, so a p behind them is no password. MariaDB's client also accepts shortened long names, in
    /// any letter case.
    /// </summary>
    [GeneratedRegex("^((?i:--((skip|disable|enable|maximum|loose|autoset)[-_])*pa(s[^=]*)?=)|-[^-DehPSu#]*p.)", RegexOptions.Singleline)]
    private static partial Regex ClientPassword();

    private static UsageException SecretOnCommandLine() => new(
        "Kata sandi dan API key tidak boleh ditulis di baris perintah, karena terlihat oleh program lain. Program akan memintanya sendiri.",
        "Passwords and API keys must not be written on the command line, where other programs can see them. The program asks for them.");

    /// <summary>Arguments for the real client. --password without a value makes it ask for the password itself.</summary>
    public IReadOnlyList<string> BuildClientArguments(bool mariaDb = false)
    {
        if (ClientArguments is not null)
            return ClientArguments;
        // Without the character set the client takes the code page of the console, and a character outside it becomes a question mark.
        List<string> result = [$"--host={Connection.Host}", $"--port={Connection.Port}", $"--user={Connection.User}", "--default-character-set=utf8mb4"];
        // Someone who asks for TLS expects it for both connections. MariaDB's client has other options for it.
        bool customTls = !Connection.TlsMode.Equals("Preferred", StringComparison.OrdinalIgnoreCase) || Connection.TlsCa is not null;
        if (customTls && mariaDb)
        {
            throw new UsageException("Klien MariaDB memakai opsi TLS sendiri. Tulis argumen klien lengkap setelah --, misalnya: -- --ssl --ssl-verify-server-cert ...",
                "The MariaDB client has its own TLS options. Write all client arguments after --, for example: -- --ssl --ssl-verify-server-cert ...");
        }
        if (customTls)
            result.Add("--ssl-mode=" + Connection.TlsMode.ToUpperInvariant() switch { "VERIFYCA" => "VERIFY_CA", "VERIFYFULL" => "VERIFY_IDENTITY", var m => m });
        if (Connection.TlsCa is { } ca)
            result.Add($"--ssl-ca={ca}");
        result.Add("--password");
        if (Database is not null)
            result.Add($"--database={Database}");
        return result;
    }

    private static (char, string) ParseShortcut(string text)
    {
        var lower = text.ToLowerInvariant();
        char letter = lower.Length == 6 && lower.StartsWith("ctrl") && lower[4] is '-' or '+' ? lower[5] : '\0';
        // c d h i j m z are Ctrl+C, Ctrl+D, Backspace, Tab, Enter (twice) and the end of input.
        return letter is >= 'a' and <= 'z' && !"cdhijmz".Contains(letter)
            ? ((char)(letter - 'a' + 1), $"Ctrl+{char.ToUpperInvariant(letter)}")
            : throw new UsageException($"Tombol '{text}' tidak bisa dipakai. Contoh: ctrl-g, ctrl-t, ctrl-o.", $"The key '{text}' cannot be used. Examples: ctrl-g, ctrl-t, ctrl-o.");
    }
}
