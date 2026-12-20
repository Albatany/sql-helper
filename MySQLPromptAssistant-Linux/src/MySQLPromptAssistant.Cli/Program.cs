using System.Reflection;
using MySqlConnector;
using MySQLPromptAssistant.Cli.Commands;
using MySQLPromptAssistant.Cli.Configuration;
using MySQLPromptAssistant.Cli.PromptUi;
using MySQLPromptAssistant.Core.Vocabulary;
using MySQLPromptAssistant.Database.Metadata;
using MySQLPromptAssistant.LinuxTerminal;
using MySQLPromptAssistant.LinuxTerminal.TerminalState;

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
            Tty.Write(LaunchOptions.Usage + "\n");
            return 0;
        default:
            Tty.Write(LaunchOptions.Usage + "\n");
            return 2;
    }
}
catch (UsageException e)
{
    Tty.Write(e.Message + "\n");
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
    Tty.Write($"Kesalahan internal: {e.GetType().Name}: {e.Message}\r\n");
    return 70;
}

static int Launch(string[] args)
{
    var options = LaunchOptions.Parse(args, AppConfig.Load(AppConfig.DefaultPath));
    if (!Tty.IsInteractive)
        throw new UsageException("Perintah ini harus dijalankan langsung di terminal, bukan lewat pipa atau berkas.");
    var helper = Path.Combine(AppContext.BaseDirectory, "mysql-pty-host");
    if (!File.Exists(helper))
        throw new UsageException($"Berkas pembantu {helper} tidak ada. Salin seluruh isi folder rilis, bukan hanya mysql-assistant.");
    var client = MysqlClient.Locate(options.MysqlPath);

    using var tty = new Tty();
    Tty.Write($"Klien: {client.Path} ({client.Version})\n");

    var password = "";
    var assistant = new Assistant(VocabularyData.Load(options.Synonyms), name => SchemaLoader.Load(options.Connection, password, name));
    for (int attempt = 1; ; attempt++)
    {
        password = tty.ReadSecret($"Kata sandi {options.Connection.User} untuk membaca skema (Enter jika tidak ada): ");
        if (password is null)
            return 130;
        if (options.Database is null)
        {
            Tty.Write("Database belum dipilih. Di asisten, ketik :schema <nama_database>.\n");
            break;
        }
        try
        {
            assistant.LoadSchema(options.Database);
            Tty.Write($"Skema {assistant.Schema!.Name}: {assistant.Schema.Tables.Count} tabel.\n");
            break;
        }
        catch (MetadataException e)
        {
            Tty.Write(e.Message + "\n");
            if (attempt == 3 || e.InnerException is not MySqlException { ErrorCode: MySqlErrorCode.AccessDenied })
            {
                Tty.Write("mysql tetap dijalankan. Coba lagi dari asisten dengan :schema <nama_database>.\n");
                break;
            }
        }
    }
    Tty.Write($"Tekan {options.ShortcutName} di prompt mysql yang kosong untuk membuka asisten.\n\n");

    var settings = new HostOptions(helper, client.Path, options.BuildClientArguments(client.IsMariaDb), options.Shortcut, options.ShortcutName, options.PromptPatterns, client.CtrlCClearsLine);
    TerminalHost host;
    try
    {
        host = new TerminalHost(settings, assistant, tty);
    }
    catch (ArgumentException e)
    {
        throw new UsageException($"Pola prompt tidak valid: {e.Message}");
    }
    return host.Run();
}
