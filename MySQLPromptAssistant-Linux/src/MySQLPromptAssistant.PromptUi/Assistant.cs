using MySQLPromptAssistant.Ai;
using MySQLPromptAssistant.Core;
using MySQLPromptAssistant.Core.ErrorAssistance;
using MySQLPromptAssistant.Core.QueryContext;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.Vocabulary;
using MySQLPromptAssistant.Database.Metadata;

namespace MySQLPromptAssistant.PromptUi;

/// <summary>The conversation behind the shortcut: requests become SQL, and lines starting with ':' are assistant commands.</summary>
public sealed partial class Assistant : IAssistant
{
    // Every example here is also a fixture, in the group "help".
    private static readonly Wording Help = new("""
        Tulis permintaan, misalnya:
          tampilkan nama pegawai yang gajinya di atas 5 juta
        Lalu lanjutkan query itu:
          yang kotanya Jakarta saja | urutkan dari gaji tertinggi | batasi 10 data
        SQL muncul di baris input mysql, dan baru berjalan setelah Anda menekan Enter.

          :mode               lihat semua mode: nlp, API key, atau AI lokal
          :mode NAMA          ganti mode, misalnya :mode gemini
          :model [NAMA]       lihat atau ganti model AI
          :schema             tampilkan tabel dan kolom
          :schema refresh     baca ulang skema
          :schema DATABASE    pindah ke skema database lain (hanya untuk asisten)
          :explain            jelaskan query terakhir
          :history            daftar query di sesi ini
          :undo               kembali ke query sebelumnya
          :reset              lupakan query sebelumnya
          :error              jelaskan galat terakhir dari mysql
          :quit-assistant     kembali ke mysql (sama dengan Esc)
        """, """
        Write a request, for example:
          show the names of employees earning over 5 million
        Then continue that query:
          only the ones whose city is Jakarta | sort by highest salary | limit to 10
        The SQL appears on mysql's input line, and only runs when you press Enter.

          :mode               show all modes: nlp, an API key, or local AI
          :mode NAME          change the mode, for example :mode gemini
          :model [NAME]       show or change the AI model
          :schema             show tables and columns
          :schema refresh     read the schema again
          :schema DATABASE    use the schema of another database (for the assistant only)
          :explain            explain the last query
          :history            the queries of this session
          :undo               go back to the query before
          :reset              forget the earlier queries
          :error              explain the last error from mysql
          :quit-assistant     back to mysql (the same as Esc)
        """);

    private static readonly Wording NoQuery = new("Belum ada query.", "There is no query yet.");
    private static readonly Wording NoSchema = new("Skema belum dimuat. Ketik :schema <nama_database>.", "No schema is loaded. Type :schema <database_name>.");

    private readonly VocabularyData _vocabulary;
    private readonly Func<string, DatabaseSchema> _loadSchema;
    private readonly AiOptions _options;
    private readonly AssistantSession _session;
    private bool _introduced;
    private string? _lastError;
    private bool _errorIsNew;
    private bool _databaseChanged;

    public Assistant(VocabularyData vocabulary, Func<string, DatabaseSchema> loadSchema, AiOptions options, Language language)
    {
        (_vocabulary, _loadSchema, _options) = (vocabulary, loadSchema, options);
        _session = new(vocabulary) { Language = language };
    }

    public DatabaseSchema? Schema => _session.Schema;
    public string Prompt => $"{Mode} ~> ";

    public void LoadSchema(string database) => _session.UseSchema(_loadSchema(database));

    public string Say(string indonesian, string english) => Say(new Wording(indonesian, english));
    public string Say(Wording wording) => wording.In(_session.Language);

    public string Opening()
    {
        var lines = new List<string>();
        if (!_introduced)
            lines.Add(Say("Tulis permintaan lalu Enter. :help untuk bantuan, Esc untuk kembali ke mysql.", "Write a request and press Enter. :help for help, Esc to go back to mysql."));
        _introduced = true;
        if (Schema is null)
            lines.Add(Say(NoSchema));
        if (_databaseChanged)
        {
            lines.Add(Say($"Database di mysql baru saja diganti. Asisten masih memakai skema {Schema?.Name ?? "(belum ada)"}; ganti dengan :schema <nama_database>.",
                $"The database in mysql was changed. The assistant still uses the schema {Schema?.Name ?? "(none)"}; change it with :schema <database_name>."));
        }
        if (_errorIsNew)
            lines.Add(Say("Perintah terakhir gagal. Ketik :error untuk penjelasannya.", "The last command failed. Type :error for an explanation."));
        _errorIsNew = false;
        return string.Join('\n', lines);
    }

    public async Task<AssistantAction> SubmitAsync(string line, bool secret, CancellationToken cancel)
    {
        var text = line.Trim();
        try
        {
            return secret ? await KeyEntered(text, cancel)
                : text.StartsWith(':') ? await Command(text, cancel)
                : _ai is null ? Answer(_session.Interpret(text))
                : await AskAi(_ai, text, cancel);
        }
        catch (AiException e)
        {
            return new(Say(e.Wording));
        }
        catch (OperationCanceledException)
        {
            return new(Say("Dibatalkan.", "Cancelled."));
        }
        catch (Exception e)
        {
            // Only the assistant has failed, and the user's mysql session must not end because of it. The message could hold a secret.
            return new(Say($"Kesalahan internal di asisten ({e.GetType().Name}). Sesi mysql tidak terganggu.", $"Internal error in the assistant ({e.GetType().Name}). The mysql session is not affected."));
        }
    }

    public void InsertedSqlEdited() => _session.MarkEdited();

    public void ClientPrinted(string line)
    {
        if (line.StartsWith("ERROR ", StringComparison.Ordinal) && ErrorAssistant.ErrorLine().IsMatch(line))
        {
            _lastError = line;
            _errorIsNew = true;
        }
        else if (line == "Database changed")
            _databaseChanged = true;
    }

    private AssistantAction Answer(Interpretation result) => result.Sql is not { } sql ? new(Say(result.Message!.Value))
        : new(sql.Multiline + string.Concat(result.Notes.Select(n => $"\n{Say("Catatan", "Note")}: {Say(n)}")), sql.SingleLine);

    private async Task<AssistantAction> Command(string text, CancellationToken cancel)
    {
        var parts = text.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var argument = parts.ElementAtOrDefault(1);
        switch (parts[0].ToLowerInvariant())
        {
            case ":help":
                return new(Say(Help));
            case ":mode":
                return await ModeCommand(argument, cancel);
            case ":model":
                return await ModelCommand(argument, cancel);
            case ":schema":
                return new(SchemaCommand(argument));
            case ":explain":
                return new(_session.History.LastOrDefault() is not { } last ? Say(NoQuery)
                    : last.Sql.Multiline + "\n" + (last.Query is null ? last.Comment : QueryExplainer.Explain(last.Query, _session.Language)));
            case ":history":
                return new(_session.History.Count == 0 ? Say(NoQuery) : string.Join('\n', _session.History.Select((q, i) => $"{i + 1,3}. {q.Sql.SingleLine}")));
            case ":undo":
                return _session.Undo() is { Sql: var sql } ? new(sql.Multiline, sql.SingleLine) : new(Say(AssistantSession.NoEarlierQuery));
            case ":reset":
                _session.Reset();
                return new(Say("Query sebelumnya dilupakan.", "The earlier queries are forgotten."));
            case ":error":
                var line = argument ?? _lastError;
                return new(line is null ? Say("Belum ada galat dari mysql di sesi ini.", "There was no error from mysql in this session.")
                    : ErrorAssistant.Explain(line, _session, _vocabulary) is { } explanation ? $"{line}\n{explanation}"
                    : Say("Itu bukan baris galat mysql.", "That is not an error line from mysql.") + " :error ERROR 1146 (42S02): Table 'a.b' doesn't exist");
            case ":quit-assistant":
                return new("", Close: true);
            default:
                return new(Say($"Perintah {parts[0]} tidak ada. Ketik :help untuk daftar perintah.", $"There is no command {parts[0]}. Type :help for the list."));
        }
    }

    private string SchemaCommand(string? argument)
    {
        if (argument is null)
            return Schema is null ? Say(NoSchema) : Describe(Schema);
        var name = argument == "refresh" ? Schema?.Name : argument;
        if (name is null)
            return Say(NoSchema);
        try
        {
            LoadSchema(name);
            _databaseChanged = false;
            return Say($"Skema {Schema!.Name} dimuat: {Schema.Tables.Count} tabel. Database yang aktif di mysql tidak berubah.",
                $"The schema {Schema.Name} is loaded: {Schema.Tables.Count} tables. The database that is active in mysql stays the same.");
        }
        catch (MetadataException e)
        {
            return Say(e.Wording);
        }
    }

    private string Describe(DatabaseSchema schema)
    {
        var lines = new List<string> { $"Database: {schema.Name}" };
        foreach (var table in schema.Tables)
        {
            lines.Add($"{(table.IsView ? "View" : Say("Tabel", "Table"))}: {table.Name}");
            int width = table.Columns.Max(c => c.Name.Length);
            foreach (var c in table.Columns)
            {
                var links = schema.ForeignKeys.Where(k => k.Table == table.Name).SelectMany(k => k.Columns.Where(p => p.Column == c.Name)
                    .Select(p => $" -> {k.ReferencedTable}.{p.Referenced}"));
                lines.Add($"  {c.Name.PadRight(width)}  {(c.Values.Count > 0 ? c.DataType : c.DataType.ToUpperInvariant())}{(c.PrimaryKey ? " PRIMARY KEY" : "")}{string.Concat(links)}");
            }
        }
        return string.Join('\n', lines);
    }
}
