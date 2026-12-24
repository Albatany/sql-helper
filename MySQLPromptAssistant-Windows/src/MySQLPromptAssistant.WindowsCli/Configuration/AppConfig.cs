using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using MySQLPromptAssistant.Core;

namespace MySQLPromptAssistant.WindowsCli.Configuration;

/// <summary>A problem to report to the user in one line, without a stack trace.</summary>
public sealed class UsageException(string id, string en) : Exception(en)
{
    public Wording Wording { get; } = new(id, en);
}

/// <summary>Optional, read-only preferences. Unknown names are an error, so a password or an API key cannot be left here unnoticed.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AppConfig
{
    public string? MysqlPath { get; init; }
    public string? Host { get; init; }
    public uint? Port { get; init; }
    public string? User { get; init; }
    public string? Database { get; init; }
    public string? TlsMode { get; init; }
    public string? TlsCa { get; init; }
    public string? Shortcut { get; init; }
    public string[]? PromptPatterns { get; init; }
    public Dictionary<string, string>? Synonyms { get; init; }

    /// <summary>"id" or "en", for everything that is said before the first request. Later answers follow the language of the requests.</summary>
    public string? Language { get; init; }

    /// <summary>The mode to start in.</summary>
    public string? Mode { get; init; }

    /// <summary>The model for each AI mode, by the name of the mode.</summary>
    public Dictionary<string, string>? Models { get; init; }

    /// <summary>The address of the service behind the mode "custom".</summary>
    public string? CustomUrl { get; init; }

    /// <summary>.NET cannot tell: it runs here without its culture data.</summary>
    [DllImport("kernel32.dll")]
    private static extern ushort GetUserDefaultUILanguage();

    public static Language SystemLanguage() => LanguageOf(GetUserDefaultUILanguage());

    internal static Language LanguageOf(ushort languageId) => languageId == 0x0421 ? Core.Language.Indonesian : Core.Language.English;

    public static string DefaultPath =>
        Path.Combine(Environment.GetEnvironmentVariable("APPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mysql-prompt-assistant", "config.json");

    public static AppConfig Load(string path)
    {
        if (!File.Exists(path))
            return new();
        try
        {
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), options) ?? new();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // Only the position is shown: the message of a JsonException can quote the file's contents.
            var (id, en) = e is JsonException j
                ? ($"baris {j.LineNumber + 1} ({j.Path}) tidak valid atau tidak dikenal. Kata sandi dan API key tidak boleh disimpan di sini.",
                    $"line {j.LineNumber + 1} ({j.Path}) is not valid or not known. Passwords and API keys do not belong here.")
                : (e.Message, e.Message);
            throw new UsageException($"Konfigurasi {path}: {id}", $"Configuration {path}: {en}");
        }
    }
}
