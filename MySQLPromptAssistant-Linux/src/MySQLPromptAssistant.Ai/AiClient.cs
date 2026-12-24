using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace MySQLPromptAssistant.Ai;

/// <param name="Cloud">Ollama lists it like the others, but passes every request on to its servers on the internet.</param>
public sealed record AiModel(string Name, bool Cloud = false);

/// <summary>Talks to one model of one service. The key is only ever sent as a header to the address of the service.</summary>
public sealed class AiClient
{
    private const int MaxResponseBytes = 4 << 20, TimeoutMinutes = 5;
    private const int LocalContextStep = 4096, MaxLocalContext = 32768, AnswerTokens = 1500;

    private readonly HttpClient _http;
    private readonly string? _key;

    public AiService Service { get; }
    public string Model { get; }

    public AiClient(AiService service, string model, string? key = null)
    {
        // Header errors quote the value, so a key that cannot be a header is refused here.
        if (key is not null && (key.Length == 0 || key.Any(c => c is <= ' ' or >= '\x7f')))
            throw new AiException("Key itu berisi spasi atau karakter yang tidak mungkin ada di API key.", "The key contains spaces or characters that no API key has.") { KeyRejected = true };
        (Service, Model, _key) = (service, model, key);
        _http = new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, // the key and the schema stay with the address that was chosen
            UseCookies = false,
            UseProxy = !service.Address.IsLoopback,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        })
        {
            BaseAddress = service.Address,
            Timeout = TimeSpan.FromMinutes(TimeoutMinutes),
            MaxResponseContentBufferSize = MaxResponseBytes,
        };
    }

    /// <param name="turns">What the user and the model said, in turns; the user comes first and last.</param>
    /// <exception cref="AiException">There is no usable answer; the message says why.</exception>
    public async Task<string> AskAsync(string instructions, IReadOnlyList<string> turns, CancellationToken cancel)
    {
        var messages = turns.Select((text, i) => new { role = i % 2 == 0 ? "user" : "assistant", content = text });
        var withInstructions = messages.Prepend(new { role = "system", content = instructions });
        var (path, body) = Service.Format switch
        {
            WireFormat.Anthropic => ("messages", (object)new { model = Model, max_tokens = 16000, system = instructions, messages }),
            WireFormat.Ollama => ("api/chat", new
            {
                model = Model,
                messages = withInstructions,
                stream = false,
                think = false,
                truncate = false, // an answer to half a schema would be wrong without saying so
                options = new { num_ctx = LocalContext(instructions.Length + turns.Sum(t => t.Length)) },
            }),
            _ => ("chat/completions", new { model = Model, messages = withInstructions }),
        };
        var json = await SendAsync(HttpMethod.Post, path, body, cancel);

        var (answer, ending) = Service.Format switch
        {
            WireFormat.Anthropic => (string.Concat(Items(json, "content").Select(block => Text(block, "text"))), Text(json, "stop_reason")),
            WireFormat.Ollama => (Text(json, "message", "content"), Text(json, "done_reason")),
            _ => (Text(json, "choices", 0, "message", "content") ?? Text(json, "choices", 0, "message", "refusal"), Text(json, "choices", 0, "finish_reason")),
        };
        if (ending is "refusal" or "content_filter")
            throw new AiException($"{Model} menolak menjawab permintaan ini.", $"{Model} declined to answer this request.");
        if (ending is "max_tokens" or "length")
            throw new AiException($"Jawaban {Model} terpotong karena terlalu panjang.", $"The answer of {Model} was cut off because it was too long.");
        return string.IsNullOrWhiteSpace(answer) ? throw Unreadable() : answer;
    }

    /// <summary>The models this key, or this computer, can use.</summary>
    public async Task<IReadOnlyList<AiModel>> ModelsAsync(CancellationToken cancel)
    {
        var (path, list, name) = Service.Format switch
        {
            WireFormat.Ollama => ("api/tags", "models", "name"),
            WireFormat.Anthropic => ("models?limit=1000", "data", "id"),
            _ => ("models", "data", "id"),
        };
        var json = await SendAsync(HttpMethod.Get, path, null, cancel);
        bool IsCloud(JsonElement model, string id) => Service.Format == WireFormat.Ollama && (Text(model, "remote_host") is { Length: > 0 } || id.EndsWith("cloud", StringComparison.OrdinalIgnoreCase));
        return [.. Items(json, list).Select(m => (Json: m, Id: Text(m, name))).Where(m => m.Id is not null)
            .Select(m => new AiModel(Clean(m.Id!.StartsWith("models/") ? m.Id[7..] : m.Id), IsCloud(m.Json, m.Id))).OrderBy(m => m.Name, StringComparer.Ordinal)];
    }

    /// <summary>Text from outside on one line, without anything a terminal would act on.</summary>
    internal static string Clean(string text, int maxLength = 300)
    {
        var line = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            bool gap = Rune.IsWhiteSpace(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse;
            if (!gap)
                line.Append(rune);
            else if (line.Length > 0 && line[^1] != ' ')
                line.Append(' ');
        }
        var result = line.ToString().TrimEnd();
        return result.Length <= maxLength ? result : result[..maxLength].TrimEnd() + "…";
    }

    /// <summary>Ollama reserves memory for this many tokens, so it gets what the request needs and not the maximum.</summary>
    /// <remarks>shortcut: guesses three characters per token, which is careful for names and SQL; ask the model's tokenizer if schemas near the limit fail.</remarks>
    private static int LocalContext(int characters)
    {
        int tokens = characters / 3 + AnswerTokens;
        return tokens <= MaxLocalContext ? (tokens + LocalContextStep - 1) / LocalContextStep * LocalContextStep : throw new AiException(
            $"Skema ini terlalu besar untuk model lokal (kira-kira {tokens} token, batasnya {MaxLocalContext}). Pakai mode nlp atau layanan dengan API key.",
            $"This schema is too large for a local model (about {tokens} tokens, the limit is {MaxLocalContext}). Use the nlp mode or a service with an API key.");
    }

    // ---- HTTP ----

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body)) { Headers = { ContentType = new("application/json") } };
        if (Service.Format == WireFormat.Anthropic)
        {
            request.Headers.Add("anthropic-version", "2026-10-21");
            request.Headers.Add("x-api-key", _key);
        }
        else if (_key is not null)
        {
            request.Headers.Add("Authorization", "Bearer " + _key);
        }
        try
        {
            using var response = await _http.SendAsync(request, cancel);
            var json = Parse(await response.Content.ReadAsByteArrayAsync(cancel));
            return !response.IsSuccessStatusCode ? throw Failure((int)response.StatusCode, json) : json.ValueKind == JsonValueKind.Object ? json : throw Unreadable();
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new AiException($"{Service.Title} tidak menjawab dalam {TimeoutMinutes} menit.", $"{Service.Title} did not answer within {TimeoutMinutes} minutes.");
        }
        catch (HttpRequestException e)
        {
            throw Unreachable(e.HttpRequestError);
        }
    }

    private AiException Unreachable(HttpRequestError error)
    {
        var host = Service.Address.Authority;
        if (Service.Format == WireFormat.Ollama && error == HttpRequestError.ConnectionError)
        {
            bool installed = !Service.Address.IsLoopback || (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(d => new[] { "ollama", "ollama.exe" }.Any(f => File.Exists(Path.Combine(d, f))));
            return installed
                ? new($"Ollama tidak berjalan di {host}. Jalankan di terminal lain: ollama serve", $"Ollama is not running at {host}. Start it in another terminal: ollama serve")
                : new($"Ollama belum terpasang. Pasang dari https://ollama.com/download, lalu jalankan: ollama pull {AiService.SuggestedLocalModel}",
                    $"Ollama is not installed. Install it from https://ollama.com/download, then run: ollama pull {AiService.SuggestedLocalModel}");
        }
        return error switch
        {
            HttpRequestError.NameResolutionError => new($"Alamat {host} tidak ditemukan. Periksa sambungan internet.", $"The address {host} was not found. Check the internet connection."),
            HttpRequestError.SecureConnectionError => new($"Sambungan aman ke {host} gagal. Periksa jam komputer, proxy, dan sertifikat.",
                $"The secure connection to {host} failed. Check the clock, the proxy and the certificates."),
            HttpRequestError.ConfigurationLimitExceeded => new($"Jawaban dari {host} terlalu besar.", $"The answer from {host} is too large."),
            _ => new($"Tidak bisa terhubung ke {host} ({error}).", $"Cannot connect to {host} ({error})."),
        };
    }

    private AiException Failure(int status, JsonElement json)
    {
        // Gemini sends some errors inside an array, and Ollama sends only a text.
        var said = Text(json, "error", "message") ?? Text(json, 0, "error", "message") ?? Text(json, "error") ?? "";
        var title = Service.Title;
        // Gemini answers 400 to a wrong key. What a service says about a key can repeat a part of it, so that is not shown.
        if (status == 401 || status == 400 && said.Contains("API key", StringComparison.OrdinalIgnoreCase))
            return new($"{title} menolak API key itu, atau membutuhkan API key.", $"{title} rejected the API key, or needs one.") { KeyRejected = true };
        if (status == 404 && Service.Format == WireFormat.Ollama)
            return new($"Model {Model} belum ada di Ollama. Jalankan di terminal lain: ollama pull {Model}", $"Ollama does not have the model {Model}. Run in another terminal: ollama pull {Model}");
        var (id, en) = status switch
        {
            402 => ($"Saldo atau kredit di {title} habis.", $"The {title} account has no credit left."),
            403 => ($"Key itu tidak boleh memakai {Model}, atau {title} tidak melayani wilayah ini.", $"The key may not use {Model}, or {title} does not serve this region."),
            404 => ($"Model {Model} tidak ada di {title}. Ketik :model untuk melihat yang tersedia.", $"{title} has no model {Model}. Type :model for the ones that are available."),
            413 => ($"Permintaan ini terlalu besar untuk {title}.", $"This request is too large for {title}."),
            429 => ($"Batas pemakaian {title} tercapai. Tunggu sebentar, atau periksa kuota akun.", $"The usage limit of {title} is reached. Wait a moment, or check the quota of the account."),
            >= 500 => ($"{title} sedang bermasalah atau sibuk (HTTP {status}). Coba lagi nanti.", $"{title} has a problem or is busy (HTTP {status}). Try again later."),
            _ => ($"{title} menolak permintaan ini (HTTP {status}).", $"{title} refused this request (HTTP {status})."),
        };
        var detail = status == 403 || said == "" ? "" : " " + Clean(_key is null ? said : said.Replace(_key, "***"));
        // Newer Claude models are closed to accounts that let nothing be stored.
        if (said.Contains("data retention", StringComparison.OrdinalIgnoreCase))
            (id, en) = (id + " Coba :model claude-opus-5-5.", en + " Try :model claude-opus-5-5.");
        return new(id + detail, en + detail);
    }

    private AiException Unreadable() => new($"Jawaban dari {Service.Title} kosong atau tidak bisa dibaca.", $"The answer from {Service.Title} is empty or cannot be read.");

    // ---- JSON ----

    private static JsonElement Parse(byte[] bytes)
    {
        try
        {
            return JsonDocument.Parse(bytes).RootElement;
        }
        catch (JsonException)
        {
            return default;
        }
    }

    /// <summary>Follows names and positions; null if the answer is built differently.</summary>
    private static JsonElement? At(JsonElement element, params object[] path)
    {
        foreach (var step in path)
        {
            if (step is string name && element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var member))
                element = member;
            else if (step is int index && element.ValueKind == JsonValueKind.Array && index < element.GetArrayLength())
                element = element[index];
            else
                return null;
        }
        return element;
    }

    private static string? Text(JsonElement element, params object[] path)
    {
        try
        {
            return At(element, path) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;
        }
        catch (InvalidOperationException)
        {
            return null; // half of a surrogate pair
        }
    }

    private static IEnumerable<JsonElement> Items(JsonElement element, string name) =>
        At(element, name) is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray() : [];
}
