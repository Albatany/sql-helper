using MySQLPromptAssistant.Ai;
using MySQLPromptAssistant.Core;

namespace MySQLPromptAssistant.PromptUi;

/// <param name="Models">The preferred model for each mode, by the name of the mode.</param>
public sealed record AiOptions(IReadOnlyDictionary<string, string> Models, string? CustomUrl);

/// <summary>
/// Who writes the SQL: the built-in language engine, or an AI model. The engine works offline and is the default;
/// a model is asked only after the user has chosen one. Keys stay in memory and are never printed, logged or written.
/// </summary>
public sealed partial class Assistant
{
    private const int ListedModels = 60;

    private readonly Dictionary<string, string> _keys = [];
    private AiClient? _ai;

    /// <summary>What to switch on once its key is typed.</summary>
    private (AiService Service, string? Model) _wanted;

    private string Mode => _ai?.Service.Name ?? "nlp";

    private AiService? FindService(string name) => name switch
    {
        "custom" => AiService.Custom(_options.CustomUrl ?? ""),
        "ollama" => AiService.Ollama(Environment.GetEnvironmentVariable("OLLAMA_HOST")),
        _ => AiService.Known.FirstOrDefault(s => s.Name == name),
    };

    private async Task<AssistantAction> AskAi(AiClient ai, string request, CancellationToken cancel)
    {
        _session.Hear(request);
        if (Schema is null)
            return new(Say(NoSchema));
        try
        {
            var (sql, comment) = await AiTranslator.TranslateAsync(ai, request, Schema, _session.Current, DateOnly.FromDateTime(DateTime.Now), cancel);
            comment = $"{ai.Model}: {(comment == "" ? Say("tidak ada penjelasan.", "no explanation.") : comment)}";
            if (sql is null)
                return new(comment);
            _session.Remember(new(sql, null, comment));
            return new($"{sql.Multiline}\n{comment}", sql.SingleLine);
        }
        catch (RequestException e)
        {
            return new(Say($"SQL dari {ai.Model} ditolak, jadi tidak ada yang disisipkan. {e.Wording.Id} Coba tulis permintaannya dengan kata lain.",
                $"The SQL from {ai.Model} was refused, so nothing is typed in. {e.Wording.En} Try the request in other words."));
        }
        catch (AiException e) when (e.KeyRejected && ai.Service.KeyVariable is not null)
        {
            return AskKey(ai.Service, ai.Model, e.Wording);
        }
    }

    // ---- :mode and :model ----

    private async Task<AssistantAction> ModeCommand(string? argument, CancellationToken cancel)
    {
        if (argument is null)
            return new(ModeList());
        var parts = argument.Split(' ', 2, StringSplitOptions.TrimEntries);
        var name = parts[0].ToLowerInvariant();
        if (name == "nlp")
        {
            _ai = null;
            return new(Say("Mode nlp aktif. Tidak ada yang keluar dari komputer ini.", "The mode is nlp. Nothing leaves this computer."));
        }
        return FindService(name) is { } service ? await Activate(service, parts.ElementAtOrDefault(1), cancel)
            : new(Say($"Mode '{name}' tidak ada.", $"There is no mode '{name}'.") + "\n" + ModeList());
    }

    private async Task<AssistantAction> ModelCommand(string? argument, CancellationToken cancel)
    {
        if (_ai is null)
            return new(Say("Mode nlp tidak memakai model AI. Pilih mode lain dengan :mode.", "The nlp mode uses no AI model. Choose another mode with :mode."));
        if (argument is not null)
            return await Activate(_ai.Service, argument, cancel);
        var available = await _ai.ModelsAsync(cancel);
        return new(Say($"Model sekarang: {_ai.Model}\nYang tersedia: {Names(available)}\nGanti dengan :model NAMA.",
            $"The model is {_ai.Model}\nAvailable: {Names(available)}\nChange it with :model NAME."));
    }

    private string ModeList()
    {
        string KeyState(AiService s) => _keys.ContainsKey(s.Name) || Environment.GetEnvironmentVariable(s.KeyVariable!) is { Length: > 0 }
            ? Say("key sudah ada", "has a key") : Say($"belum ada key ({s.KeyVariable})", $"no key yet ({s.KeyVariable})");
        var lines = new List<string>
        {
            Say($"Mode sekarang: {Mode}", $"The mode is {Mode}") + (_ai is null ? "" : $" ({_ai.Model})"),
            "",
            "  nlp      " + Say("tata bahasa bawaan, tanpa internet dan tanpa key", "the built-in grammar, without internet or keys"),
        };
        lines.AddRange(AiService.Known.Select(s => $"  {s.Name,-8} {_options.Models.GetValueOrDefault(s.Name) ?? s.DefaultModel,-22} {KeyState(s)}"));
        lines.Add("  custom   " + (_options.CustomUrl ?? Say("layanan lain berformat OpenAI, lewat \"customUrl\" di config.json", "another service in the OpenAI format: \"customUrl\" in config.json")));
        lines.Add("  ollama   " + Say("model AI di komputer ini, lewat Ollama", "an AI model on this computer, through Ollama"));
        lines.Add("");
        lines.Add(Say("Ganti dengan :mode NAMA atau :mode NAMA MODEL. Key yang belum ada akan ditanya.", "Change it with :mode NAME or :mode NAME MODEL. It asks for a missing key."));
        return string.Join('\n', lines);
    }

    /// <summary>Switches only when nothing is missing; until then the mode stays as it is.</summary>
    private async Task<AssistantAction> Activate(AiService service, string? wanted, CancellationToken cancel)
    {
        var model = wanted ?? _options.Models.GetValueOrDefault(service.Name) ?? service.DefaultModel;
        if (service.KeyVariable is { } variable && !_keys.ContainsKey(service.Name))
        {
            if (Environment.GetEnvironmentVariable(variable)?.Trim() is { Length: > 0 } key)
                _keys[service.Name] = key;
            else if (!service.Address.IsLoopback)
                return AskKey(service, model);
        }
        bool cloud = false;
        try
        {
            var client = new AiClient(service, model ?? "", _keys.GetValueOrDefault(service.Name));
            if (model is null || service.Format == WireFormat.Ollama)
            {
                var available = await client.ModelsAsync(cancel);
                var found = model is null ? available.Count == 1 ? available[0] : null : available.FirstOrDefault(m => m.Name == model || m.Name == model + ":latest");
                if (found is null)
                    return new(Missing(service, model, available));
                client = new AiClient(service, found.Name, _keys.GetValueOrDefault(service.Name));
                cloud = found.Cloud;
            }
            _ai = client;
        }
        catch (AiException e) when (e.KeyRejected && service.KeyVariable is not null)
        {
            return AskKey(service, model, e.Wording);
        }
        return new(Say($"Mode {Mode} aktif, model {_ai.Model}.", $"The mode is {Mode}, with the model {_ai.Model}.") + "\n" + Privacy(service, cloud) + "\n"
            + Say("Baca SQL-nya sebelum menekan Enter: AI bisa salah mengerti.", "Read the SQL before you press Enter: an AI model can misunderstand."));
    }

    /// <summary>Who receives what. A program on this computer can pass things on, so only what is certain is said about it.</summary>
    private string Privacy(AiService service, bool cloud)
    {
        var (address, local) = (service.Address.Authority, service.Address.IsLoopback);
        if (local && !cloud)
            return Say($"Permintaan dan skema hanya dikirim ke {address}, di komputer ini.\nJawaban pertama bisa lama, karena model harus dimuat.",
                $"The request and the schema are only sent to {address}, on this computer.\nThe first answer can take long, because the model has to be loaded.");
        var (openly, openlyEn) = local || service.Address.Scheme == Uri.UriSchemeHttps ? ("", "") : (" tanpa enkripsi", " without encryption");
        string Receivers(string and) => local ? "ollama.com" : cloud ? address + and + "ollama.com" : address;
        return Say($"Yang dikirim{openly} ke {Receivers(" dan ")}:\n  permintaan Anda, nama dan tipe kolom, dan SQL terakhir.\nIsi tabel dan kata sandi tidak dikirim.",
            $"Sent{openlyEn} to {Receivers(" and ")}:\n  your request, the names and types of the columns, and the last SQL.\nTable rows and passwords are not sent.");
    }

    private string Missing(AiService service, string? model, IReadOnlyList<AiModel> available)
    {
        var unchanged = Say($"Mode tetap {Mode}.", $"The mode is still {Mode}.");
        if (service.Format == WireFormat.Ollama && (model is not null || available.Count == 0))
        {
            var pull = "ollama pull " + (model ?? AiService.SuggestedLocalModel);
            return Say($"Model {model ?? "AI"} belum ada di Ollama. Jalankan di terminal lain: {pull}", $"Ollama has no {(model is null ? "" : model + " ")}model yet. Run in another terminal: {pull}")
                + (available.Count == 0 ? "" : "\n" + Say($"Yang sudah ada: {Names(available)}", $"It has: {Names(available)}")) + "\n" + unchanged;
        }
        return Say($"Pilih modelnya: :mode {service.Name} MODEL\nYang tersedia: {Names(available)}", $"Choose a model: :mode {service.Name} MODEL\nAvailable: {Names(available)}") + "\n" + unchanged;
    }

    private static string Names(IReadOnlyList<AiModel> models) => string.Join(", ", models.Take(ListedModels).Select(m => m.Name)) + (models.Count > ListedModels ? $", … (+{models.Count - ListedModels})" : "");

    // ---- keys ----

    private AssistantAction AskKey(AiService service, string? model, Wording? problem = null)
    {
        _keys.Remove(service.Name);
        _wanted = (service, model);
        return new((problem is { } p ? Say(p) + "\n" : "") + Say(
                $"Masukkan API key {service.Title}, atau Enter kosong untuk batal.\nKey hanya ada di memori dan hilang saat program ditutup.\nSupaya tidak ditanya lagi, isi {service.KeyVariable} sebelum menjalankan program.",
                $"Enter the API key for {service.Title}, or nothing to cancel.\nThe key stays in memory and is gone when the program ends.\nTo avoid this question, set {service.KeyVariable} before starting the program."),
            AskSecret: "API key: ");
    }

    private Task<AssistantAction> KeyEntered(string key, CancellationToken cancel)
    {
        _keys[_wanted.Service.Name] = key;
        return Activate(_wanted.Service, _wanted.Model, cancel);
    }
}
