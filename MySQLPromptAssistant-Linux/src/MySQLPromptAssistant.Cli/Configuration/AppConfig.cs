using System.Text.Json;
using System.Text.Json.Serialization;

namespace MySQLPromptAssistant.Cli.Configuration;

/// <summary>A problem to report to the user in one line, without a stack trace.</summary>
public sealed class UsageException(string message) : Exception(message);

/// <summary>Optional, read-only preferences. Unknown names are an error, so a password cannot be left here unnoticed.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AppConfig
{
    public string? MysqlPath { get; init; }
    public string? Host { get; init; }
    public uint? Port { get; init; }
    public string? User { get; init; }
    public string? Database { get; init; }
    public string? Socket { get; init; }
    public string? TlsMode { get; init; }
    public string? TlsCa { get; init; }
    public string? Shortcut { get; init; }
    public string[]? PromptPatterns { get; init; }
    public Dictionary<string, string>? Synonyms { get; init; }

    public static string DefaultPath
    {
        get
        {
            var root = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrEmpty(root) || !Path.IsPathRooted(root))
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(root, "mysql-prompt-assistant", "config.json");
        }
    }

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
            var where = e is JsonException j ? $"baris {j.LineNumber + 1} ({j.Path}) tidak valid atau tidak dikenal. Kata sandi tidak boleh disimpan di sini." : e.Message;
            throw new UsageException($"Konfigurasi {path}: {where}");
        }
    }
}
