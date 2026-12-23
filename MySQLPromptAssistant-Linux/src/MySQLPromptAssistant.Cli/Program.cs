using System.Reflection;
using MySqlConnector;
using MySQLPromptAssistant.Cli.Commands;
using MySQLPromptAssistant.Cli.Configuration;
using MySQLPromptAssistant.Core;
using MySQLPromptAssistant.Core.Vocabulary;
using MySQLPromptAssistant.Database.Metadata;
using MySQLPromptAssistant.LinuxTerminal;
using MySQLPromptAssistant.LinuxTerminal.TerminalState;
using MySQLPromptAssistant.PromptUi;

var language = AppConfig.SystemLanguage();
try
{
    switch (args.FirstOrDefault())
    {
        case "launch":
            return Launch(args[1..]);
        case "--version":
            Tty.Write($"mysql-assistant {Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion}\n");
            return 0;
        case "--help" or "-h" or "help":
            Tty.Write(LaunchOptions.Usage.In(language) + "\n");
            return 0;
        default:
            Tty.Write(LaunchOptions.Usage.In(language) + "\n");
            return 2;
    }
}
catch (UsageException e)
{
    Tty.Write(e.Wording.In(language) + "\n");
    return 2;
}
catch (IOException e)
{
    // The terminal went away, so there is nobody to tell; stderr may still be a log.
    using var stderr = new StreamWriter("/dev/stderr");
    stderr.WriteLine(e.Message);
    return 1;
}
catch (Exception e)
{
    // Caught so that the cleanup above this point always runs; an unhandled exception may skip it.
    Tty.Write($"{Say("Kesalahan internal", "Internal error")}: {e.GetType().Name}: {e.Message}\r\n");
    return 70;
}

string Say(string indonesian, string english) => new Wording(indonesian, english).In(language);

int Launch(string[] args)
{
    var config = AppConfig.Load(AppConfig.DefaultPath);
    language = config.Language switch
    {
        null => language,
        "id" => Language.Indonesian,
        "en" => Language.English,
        _ => throw new UsageException("\"language\" di config.json harus \"id\" atau \"en\".", "\"language\" in config.json must be \"id\" or \"en\"."),
    };
    var options = LaunchOptions.Parse(args, config);
    if (!Tty.IsInteractive)
        throw new UsageException("Perintah ini harus dijalankan langsung di terminal, bukan lewat pipa atau berkas.", "This command must run directly in a terminal, not through a pipe or a file.");
    var helper = Path.Combine(AppContext.BaseDirectory, "mysql-pty-host");
    if (!File.Exists(helper))
    {
        throw new UsageException($"Berkas pembantu {helper} tidak ada. Salin seluruh isi folder rilis, bukan hanya mysql-assistant.",
            $"The helper file {helper} is missing. Copy the whole release folder, not only mysql-assistant.");
    }
    var client = MysqlClient.Locate(options.MysqlPath);

    using var tty = new Tty();
    Tty.Write($"{Say("Klien", "Client")}: {client.Path} ({client.Version})\n");

    var password = "";
    var assistant = new Assistant(VocabularyData.Load(options.Synonyms), name => SchemaLoader.Load(options.Connection, password, name), options.Ai, language);
    for (int attempt = 1; ; attempt++)
    {
        password = tty.ReadSecret(Say($"Kata sandi {options.Connection.User} untuk membaca skema (Enter jika tidak ada): ", $"Password of {options.Connection.User} for reading the schema (Enter if there is none): "));
        if (password is null)
            return 130;
        if (options.Database is null)
        {
            Tty.Write(Say("Database belum dipilih. Di asisten, ketik :schema <nama_database>.", "No database is chosen. In the assistant, type :schema <database_name>.") + "\n");
            break;
        }
        try
        {
            assistant.LoadSchema(options.Database);
            Tty.Write(Say($"Skema {assistant.Schema!.Name}: {assistant.Schema.Tables.Count} tabel.", $"Schema {assistant.Schema.Name}: {assistant.Schema.Tables.Count} tables.") + "\n");
            break;
        }
        catch (MetadataException e)
        {
            Tty.Write(e.Wording.In(language) + "\n");
            if (attempt == 3 || e.InnerException is not MySqlException { ErrorCode: MySqlErrorCode.AccessDenied })
            {
                Tty.Write(Say("mysql tetap dijalankan. Coba lagi dari asisten dengan :schema <nama_database>.", "mysql starts anyway. Try again in the assistant with :schema <database_name>.") + "\n");
                break;
            }
        }
    }
    if (options.Mode is { } mode)
    {
        // The same as typing it in the assistant, so a missing key or model is handled the same way.
        var answer = assistant.SubmitAsync($":mode {mode}", secret: false, CancellationToken.None).GetAwaiter().GetResult();
        Tty.Write(answer.Text + "\n");
        if (answer.AskSecret is { } prompt && tty.ReadSecret(prompt) is { Length: > 0 } key)
            Tty.Write(assistant.SubmitAsync(key, secret: true, CancellationToken.None).GetAwaiter().GetResult().Text + "\n");
    }
    Tty.Write(Say($"Tekan {options.ShortcutName} di prompt mysql yang kosong untuk membuka asisten.", $"Press {options.ShortcutName} at an empty mysql prompt to open the assistant.") + "\n\n");

    var settings = new HostOptions(helper, client.Path, options.BuildClientArguments(client.IsMariaDb), options.Shortcut, options.ShortcutName, options.PromptPatterns, client.CtrlCClearsLine);
    TerminalHost host;
    try
    {
        host = new TerminalHost(settings, assistant, tty);
    }
    catch (ArgumentException e)
    {
        throw new UsageException($"Pola prompt tidak valid: {e.Message}", $"The prompt pattern is not valid: {e.Message}");
    }
    return host.Run();
}
