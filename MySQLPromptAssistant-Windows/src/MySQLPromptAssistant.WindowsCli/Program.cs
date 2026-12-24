using System.Reflection;
using System.Runtime.InteropServices;
using MySqlConnector;
using MySQLPromptAssistant.Core;
using MySQLPromptAssistant.Core.Vocabulary;
using MySQLPromptAssistant.Database.Metadata;
using MySQLPromptAssistant.PromptUi;
using MySQLPromptAssistant.WindowsCli.Commands;
using MySQLPromptAssistant.WindowsCli.Configuration;
using MySQLPromptAssistant.WindowsTerminal;
using MySQLPromptAssistant.WindowsTerminal.ConPtyHost;
using MySQLPromptAssistant.WindowsTerminal.TerminalState;

const string helperVerb = "--terminal-helper"; // for the program itself: it runs a second time inside the client's console
var language = AppConfig.SystemLanguage();
SetErrorMode(0x8003); // .NET sets 0x8001. The 2 means: no crash report, because it would contain the environment variables, and with them an API key.
try
{
    switch (args)
    {
        case [helperVerb, var questions, var answers]:
            return Helper.Run(questions, answers);
        case ["launch", ..]:
            return Launch(args[1..]);
        case ["--version", ..]:
            Print($"MySQLPromptAssistant {Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion}");
            return 0;
        case ["--help" or "-h" or "help", ..]:
            Print(LaunchOptions.Usage.In(language));
            return 0;
        default:
            Print(LaunchOptions.Usage.In(language));
            return 2;
    }
}
catch (UsageException e)
{
    Print(e.Wording.In(language));
    return 2;
}
catch (IOException e)
{
    // The console went away, so there is nobody to tell; stderr may still be a file.
    Console.Error.WriteLine(e.Message);
    return 1;
}
catch (Exception e)
{
    // Caught so that the cleanup above this point always runs; an unhandled exception may skip it.
    Print($"{Say("Kesalahan internal", "Internal error")}: {e.GetType().Name}: {e.Message}");
    return 70;
}

string Say(string indonesian, string english) => new Wording(indonesian, english).In(language);

void Print(string text)
{
    text = text.ReplaceLineEndings("\r\n") + "\r\n";
    if (Console.IsOutputRedirected)
    {
        Console.Out.Write(text);
        return;
    }
    using var console = new UserConsole(); // System.Console loses characters that the code page of the console does not have
    console.Write(text);
}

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
    if (!UserConsole.IsInteractive)
        throw new UsageException("Perintah ini harus dijalankan langsung di terminal, bukan lewat pipa atau berkas.", "This command must run directly in a terminal, not through a pipe or a file.");
    if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        throw new UsageException("Program ini membutuhkan Windows 10 versi 1809 atau yang lebih baru.", "This program needs Windows 10 version 1809 or later.");
    var client = MysqlClient.Locate(options.MysqlPath);

    using var console = new UserConsole();
    Print($"{Say("Klien", "Client")}: {client.Path} ({client.Version})");

    var password = "";
    var assistant = new Assistant(VocabularyData.Load(options.Synonyms), name => SchemaLoader.Load(options.Connection, password, name), options.Ai, language);
    for (int attempt = 1; ; attempt++)
    {
        password = console.ReadSecret(Say($"Kata sandi {options.Connection.User} untuk membaca skema (Enter jika tidak ada): ", $"Password of {options.Connection.User} for reading the schema (Enter if there is none): "));
        if (password is null)
            return 130;
        if (options.Database is null)
        {
            Print(Say("Database belum dipilih. Di asisten, ketik :schema <nama_database>.", "No database is chosen. In the assistant, type :schema <database_name>."));
            break;
        }
        try
        {
            assistant.LoadSchema(options.Database);
            Print(Say($"Skema {assistant.Schema!.Name}: {assistant.Schema.Tables.Count} tabel.", $"Schema {assistant.Schema.Name}: {assistant.Schema.Tables.Count} tables."));
            break;
        }
        catch (MetadataException e)
        {
            Print(e.Wording.In(language));
            if (attempt == 3 || e.InnerException is not MySqlException { ErrorCode: MySqlErrorCode.AccessDenied })
            {
                Print(Say("mysql tetap dijalankan. Coba lagi dari asisten dengan :schema <nama_database>.", "mysql starts anyway. Try again in the assistant with :schema <database_name>."));
                break;
            }
        }
    }
    if (options.Mode is { } mode)
    {
        // The same as typing it in the assistant, so a missing key or model is handled the same way.
        var answer = assistant.SubmitAsync($":mode {mode}", secret: false, CancellationToken.None).GetAwaiter().GetResult();
        Print(answer.Text);
        if (answer.AskSecret is { } prompt && console.ReadSecret(prompt) is { Length: > 0 } key)
            Print(assistant.SubmitAsync(key, secret: true, CancellationToken.None).GetAwaiter().GetResult().Text);
    }
    Print(Say($"Tekan {options.ShortcutName} di prompt mysql yang kosong untuk membuka asisten.", $"Press {options.ShortcutName} at an empty mysql prompt to open the assistant.") + "\n");

    var settings = new HostOptions([Environment.ProcessPath!, helperVerb], client.Path, options.BuildClientArguments(client.IsMariaDb), options.Shortcut, options.ShortcutName, options.PromptPatterns, client.IsMariaDb, client.CtrlCClearsLine);
    TerminalHost host;
    try
    {
        host = new TerminalHost(settings, assistant, console);
    }
    catch (ArgumentException e)
    {
        throw new UsageException($"Pola prompt tidak valid: {e.Message}", $"The prompt pattern is not valid: {e.Message}");
    }
    return host.Run();
}

[DllImport("kernel32.dll")]
static extern uint SetErrorMode(uint mode);
