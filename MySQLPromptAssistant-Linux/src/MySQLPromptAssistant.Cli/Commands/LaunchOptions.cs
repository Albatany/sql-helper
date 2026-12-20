using MySQLPromptAssistant.Cli.Configuration;
using MySQLPromptAssistant.Database.Connection;

namespace MySQLPromptAssistant.Cli.Commands;

public sealed record LaunchOptions(ConnectionSettings Connection, string? Database, string? MysqlPath, byte Shortcut, string ShortcutName,
    IReadOnlyList<string> PromptPatterns, IReadOnlyDictionary<string, string> Synonyms, IReadOnlyList<string>? ClientArguments)
{
    public const string Usage = """
        MySQL Prompt Assistant - menulis SQL dari bahasa Indonesia ke klien mysql yang asli

        Pemakaian:
          mysql-assistant launch [opsi] [-- argumen untuk klien mysql]
          mysql-assistant --help | --version

        Opsi:
          --mysql-path PATH       klien mysql atau mariadb (bawaan: dicari di PATH)
          --db-host HOST          server (bawaan: 127.0.0.1)
          --db-port PORT          port (bawaan: 3306)
          --db-socket PATH        socket Unix, sebagai ganti host dan port
          --db-user USER          nama pengguna (bawaan: pengguna Linux saat ini)
          --db-name DATABASE      database yang skemanya dibaca asisten
          --tls-mode MODE         Disabled, Preferred (bawaan), Required, VerifyCA, VerifyFull; berlaku juga untuk klien
          --tls-ca PATH           sertifikat CA
          --shortcut KEY          tombol pembuka asisten (bawaan: ctrl-g)
          --prompt-pattern REGEX  pola untuk prompt mysql yang diubah; boleh diulang

        Argumen setelah -- diteruskan apa adanya ke klien mysql. Tanpa itu, klien dijalankan dengan opsi koneksi di atas
        dan meminta kata sandinya sendiri. Kata sandi tidak boleh ditulis di baris perintah.
        """;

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
            if (name is not ("--mysql-path" or "--db-host" or "--db-port" or "--db-socket" or "--db-user" or "--db-name" or "--tls-mode" or "--tls-ca" or "--shortcut" or "--prompt-pattern"))
                throw new UsageException(name.Contains("password") ? PasswordMessage : $"Opsi '{name}' tidak dikenal. Lihat mysql-assistant --help.");
            value ??= i + 1 < args.Count && args[i + 1] != "--" ? args[++i] : throw new UsageException($"Nilai untuk {name} belum ditulis.");
            if (name == "--prompt-pattern")
                patterns.Add(value);
            else
                values[name] = value;
        }
        if (client?.Any(a => a.StartsWith("--password", StringComparison.Ordinal) && a.Contains('=') || a.StartsWith("-p", StringComparison.Ordinal) && a.Length > 2) == true)
            throw new UsageException(PasswordMessage);

        string? Value(string name, string? fallback) => values.GetValueOrDefault(name, fallback!);
        var port = config.Port ?? 3306;
        if (values.TryGetValue("--db-port", out var text) && (!uint.TryParse(text, out port) || port is 0 or > 65535))
            throw new UsageException($"Port '{text}' tidak valid.");
        var tls = Value("--tls-mode", config.TlsMode) ?? "Preferred";
        if (!ConnectionSettings.TlsModes.Contains(tls, StringComparer.OrdinalIgnoreCase))
            throw new UsageException($"Mode TLS '{tls}' tidak dikenal. Pilihan: {string.Join(", ", ConnectionSettings.TlsModes)}.");
        var (key, keyName) = ParseShortcut(Value("--shortcut", config.Shortcut) ?? "ctrl-g");

        return new(
            new(Value("--db-host", config.Host) ?? "127.0.0.1", port, Value("--db-user", config.User) ?? Environment.UserName,
                Value("--db-socket", config.Socket), tls, Value("--tls-ca", config.TlsCa)),
            Value("--db-name", config.Database), Value("--mysql-path", config.MysqlPath), key, keyName, patterns,
            config.Synonyms ?? [], client is { Count: > 0 } ? client : null);
    }

    private const string PasswordMessage =
        "Kata sandi tidak boleh ditulis di baris perintah, karena terlihat oleh pengguna lain. Klien mysql akan memintanya sendiri.";

    /// <summary>Arguments for the real client. --password without a value makes it ask for the password itself.</summary>
    public IReadOnlyList<string> BuildClientArguments(bool mariaDb = false)
    {
        if (ClientArguments is not null)
            return ClientArguments;
        List<string> result = Connection.Socket is { } socket ? [$"--socket={socket}"] : [$"--host={Connection.Host}", $"--port={Connection.Port}"];
        result.Add($"--user={Connection.User}");
        // Someone who asks for TLS expects it for both connections. MariaDB's client has other options for it.
        bool customTls = !Connection.TlsMode.Equals("Preferred", StringComparison.OrdinalIgnoreCase) || Connection.TlsCa is not null;
        if (customTls && mariaDb)
            throw new UsageException("Klien MariaDB memakai opsi TLS sendiri. Tulis argumen klien lengkap setelah --, misalnya: -- --ssl --ssl-verify-server-cert ...");
        if (customTls)
            result.Add("--ssl-mode=" + Connection.TlsMode.ToUpperInvariant() switch { "VERIFYCA" => "VERIFY_CA", "VERIFYFULL" => "VERIFY_IDENTITY", var m => m });
        if (Connection.TlsCa is { } ca)
            result.Add($"--ssl-ca={ca}");
        result.Add("--password");
        if (Database is not null)
            result.Add($"--database={Database}");
        return result;
    }

    private static (byte, string) ParseShortcut(string text)
    {
        var lower = text.ToLowerInvariant();
        char letter = lower.Length == 6 && lower.StartsWith("ctrl") && lower[4] is '-' or '+' ? lower[5] : '\0';
        // c d h i j m z are Ctrl+C, Ctrl+D, Backspace, Tab, Enter (twice) and suspend.
        return letter is >= 'a' and <= 'z' && !"cdhijmz".Contains(letter)
            ? ((byte)(letter - 'a' + 1), $"Ctrl+{char.ToUpperInvariant(letter)}")
            : throw new UsageException($"Tombol '{text}' tidak bisa dipakai. Contoh: ctrl-g, ctrl-t, ctrl-o.");
    }
}
