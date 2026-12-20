using MySQLPromptAssistant.Core.ErrorAssistance;
using MySQLPromptAssistant.Core.QueryContext;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlBuilder;
using MySQLPromptAssistant.Core.Vocabulary;
using MySQLPromptAssistant.Database.Metadata;
using MySQLPromptAssistant.LinuxTerminal;

namespace MySQLPromptAssistant.Cli.PromptUi;

/// <summary>The conversation behind the shortcut: requests become SQL, and lines starting with ':' are assistant commands.</summary>
public sealed class Assistant(VocabularyData vocabulary, Func<string, DatabaseSchema> loadSchema) : IAssistant
{
    private const string Help = """
        Tulis permintaan, misalnya: tampilkan nama pegawai yang gajinya di atas 5 juta
        Lanjutkan query terakhir:   tambahkan kondisi ... | urutkan ... | batasi 10 data | hapus pengurutan
        SQL disisipkan ke baris input mysql. SQL baru berjalan setelah Anda menekan Enter di sana.

          :schema             tampilkan tabel dan kolom
          :schema refresh     baca ulang skema
          :schema DATABASE    pindah ke skema database lain (hanya untuk asisten)
          :explain            jelaskan query terakhir
          :history            daftar query di sesi ini
          :undo               kembali ke query sebelumnya
          :reset              lupakan query sebelumnya
          :error              jelaskan galat terakhir dari mysql
          :quit-assistant     kembali ke mysql (sama dengan Esc)
        """;

    private readonly AssistantSession _session = new(vocabulary);
    private bool _introduced;
    private string? _lastError;
    private bool _errorIsNew;
    private bool _databaseChanged;

    public DatabaseSchema? Schema => _session.Schema;

    public void LoadSchema(string database) => _session.UseSchema(loadSchema(database));

    public string Opening()
    {
        var lines = new List<string>();
        if (!_introduced)
            lines.Add("Tulis permintaan lalu Enter. :help untuk bantuan, Esc untuk kembali ke mysql.");
        _introduced = true;
        if (Schema is null)
            lines.Add("Skema belum dimuat. Ketik :schema <nama_database>.");
        if (_databaseChanged)
            lines.Add($"Database di mysql baru saja diganti. Asisten masih memakai skema {Schema?.Name ?? "(belum ada)"}; ganti dengan :schema <nama_database>.");
        if (_errorIsNew)
            lines.Add("Perintah terakhir gagal. Ketik :error untuk penjelasannya.");
        _errorIsNew = false;
        return string.Join('\n', lines);
    }

    public AssistantAction Submit(string request)
    {
        var text = request.Trim();
        return text.StartsWith(':') ? Command(text) : Answer(_session.Interpret(text));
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

    private static AssistantAction Answer(Interpretation result)
    {
        if (result.Query is null)
            return new(result.Message!);
        var text = SqlSerializer.ToMultiline(result.Query) + string.Concat(result.Notes.Select(n => $"\nCatatan: {n}"));
        return new(text, SqlSerializer.ToSingleLine(result.Query));
    }

    private AssistantAction Command(string text)
    {
        var parts = text.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var argument = parts.ElementAtOrDefault(1);
        switch (parts[0].ToLowerInvariant())
        {
            case ":help":
                return new(Help);
            case ":schema":
                return new(SchemaCommand(argument));
            case ":explain":
                return new(_session.Last is { } query ? SqlSerializer.ToMultiline(query) + "\n" + QueryExplainer.Explain(query) : "Belum ada query.");
            case ":history":
                return new(_session.History.Count == 0 ? "Belum ada query."
                    : string.Join('\n', _session.History.Select((q, i) => $"{i + 1,3}. {SqlSerializer.ToSingleLine(q)}")));
            case ":undo":
                return Answer(_session.Undo());
            case ":reset":
                _session.Reset();
                return new("Query sebelumnya dilupakan.");
            case ":error":
                var line = argument ?? _lastError;
                return new(line is null ? "Belum ada galat dari mysql di sesi ini."
                    : ErrorAssistant.Explain(line, _session, vocabulary) is { } explanation ? $"{line}\n{explanation}"
                    : "Itu bukan baris galat mysql. Contoh: :error ERROR 1146 (42S02): Table 'a.b' doesn't exist");
            case ":quit-assistant":
                return new("", Close: true);
            default:
                return new($"Perintah {parts[0]} tidak ada. Ketik :help untuk daftar perintah.");
        }
    }

    private string SchemaCommand(string? argument)
    {
        if (argument is null)
            return Schema is null ? "Skema belum dimuat. Ketik :schema <nama_database>." : Describe(Schema);
        var name = argument == "refresh" ? Schema?.Name : argument;
        if (name is null)
            return "Belum ada skema untuk dibaca ulang. Ketik :schema <nama_database>.";
        try
        {
            LoadSchema(name);
            _databaseChanged = false;
            return $"Skema {Schema!.Name} dimuat: {Schema.Tables.Count} tabel. Database yang aktif di mysql tidak berubah.";
        }
        catch (MetadataException e)
        {
            return e.Message;
        }
    }

    private static string Describe(DatabaseSchema schema)
    {
        var lines = new List<string> { $"Database: {schema.Name}" };
        foreach (var table in schema.Tables)
        {
            lines.Add($"{(table.IsView ? "View" : "Tabel")}: {table.Name}");
            int width = table.Columns.Max(c => c.Name.Length);
            foreach (var c in table.Columns)
            {
                var links = schema.ForeignKeys.Where(k => k.Table == table.Name).SelectMany(k => k.Columns.Where(p => p.Column == c.Name)
                    .Select(p => $" -> {k.ReferencedTable}.{p.Referenced}"));
                lines.Add($"  {c.Name.PadRight(width)}  {c.DataType.ToUpperInvariant()}{(c.PrimaryKey ? " PRIMARY KEY" : "")}{string.Concat(links)}");
            }
        }
        return string.Join('\n', lines);
    }
}
