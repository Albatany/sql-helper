using MySQLPromptAssistant.Core;

namespace MySQLPromptAssistant.Ai;

public enum WireFormat { ChatCompletions, Anthropic, Ollama }

/// <summary>A problem with an AI service. The wording is meant for the user; it never contains the key.</summary>
public sealed class AiException(string id, string en) : Exception(en)
{
    public Wording Wording { get; } = new(id, en);

    /// <summary>The service wants another key.</summary>
    public bool KeyRejected { get; init; }
}

/// <param name="KeyVariable">The environment variable that may hold the key; null if the service has no keys.</param>
/// <param name="DefaultModel">Null if there is no model that everybody has.</param>
public sealed record AiService(string Name, string Title, WireFormat Format, Uri Address, string? KeyVariable = null, string? DefaultModel = null)
{
    public const string SuggestedLocalModel = "qwen2.5-coder:3b";
    private const int OllamaPort = 11434;

    /// <summary>The services with a fixed address.</summary>
    public static readonly IReadOnlyList<AiService> Known =
    [
        new("openai", "OpenAI", WireFormat.ChatCompletions, new("https://api.openai.com/v1/"), "OPENAI_API_KEY", "gpt-6.3-astra"),
        // Google offers the OpenAI format next to its own.
        new("gemini", "Google Gemini", WireFormat.ChatCompletions, new("https://generativelanguage.googleapis.com/v1beta/openai/"), "GEMINI_API_KEY", "gemini-flash-latest"),
        new("claude", "Anthropic Claude", WireFormat.Anthropic, new("https://api.anthropic.com/v1/"), "ANTHROPIC_API_KEY", "claude-opus-5-6"),
    ];

    /// <summary>Any other service with the OpenAI format, given by its base address, such as "https://openrouter.ai/api/v1".</summary>
    public static AiService Custom(string address)
    {
        // A key must never travel unencrypted, and an address with a password in it would end up on the screen.
        if (!Uri.TryCreate(address.TrimEnd('/') + "/", UriKind.Absolute, out var uri) || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != ""
            || uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
        {
            throw new AiException("Isi \"customUrl\" di config.json dengan alamat lengkap, misalnya https://openrouter.ai/api/v1.\nAlamat http:// hanya boleh untuk komputer ini.",
                "Set \"customUrl\" in config.json to a complete address, such as https://openrouter.ai/api/v1.\nAn http:// address is only allowed for this computer.");
        }
        return new("custom", uri.Authority, WireFormat.ChatCompletions, uri, "MPA_API_KEY");
    }

    /// <param name="host">The value of OLLAMA_HOST, which Ollama itself uses too: "host", "host:port" or a URL.</param>
    public static AiService Ollama(string? host)
    {
        var text = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host.Trim();
        bool hasScheme = text.Contains("://");
        text = (hasScheme ? "" : "http://") + (text.StartsWith(':') ? "127.0.0.1" : "") + text.TrimEnd('/') + "/";
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo != "")
            throw new AiException("Isi OLLAMA_HOST bukan alamat yang valid.", "OLLAMA_HOST is not a valid address.");
        var address = new UriBuilder(uri);
        if (!hasScheme && uri.IsDefaultPort)
            address.Port = OllamaPort;
        // The server listens on "every address"; it is reached on this one.
        if (uri.Host is "0.0.0.0" or "[::]")
            address.Host = "127.0.0.1";
        return new("ollama", "Ollama", WireFormat.Ollama, address.Uri);
    }
}
