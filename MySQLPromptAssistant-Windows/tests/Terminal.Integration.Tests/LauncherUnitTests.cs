using System.Text;
using MySQLPromptAssistant.Core;
using MySQLPromptAssistant.WindowsCli.Commands;
using MySQLPromptAssistant.WindowsCli.Configuration;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

public class LaunchOptionsTests
{
    private static LaunchOptions Parse(params string[] args) => LaunchOptions.Parse(args, new AppConfig());

    [Fact]
    public void DefaultClientArgumentsCarryNoSecret()
    {
        Assert.Equal(["--host=10.0.0.5", "--port=3307", "--user=ani", "--default-character-set=utf8mb4", "--password", "--database=toko"],
            Parse("--db-host", "10.0.0.5", "--db-port=3307", "--db-user", "ani", "--db-name", "toko", "--").BuildClientArguments());
        Assert.Equal(["--login-path=kerja", "a b", "-p"], Parse("--", "--login-path=kerja", "a b", "-p").BuildClientArguments());
    }

    [Fact]
    public void TlsChoiceAppliesToTheClientToo()
    {
        var options = Parse("--db-user", "ani", "--tls-mode", "verifyfull", "--tls-ca", @"C:\ca.pem");
        Assert.Equal(["--host=127.0.0.1", "--port=3306", "--user=ani", "--default-character-set=utf8mb4", "--ssl-mode=VERIFY_IDENTITY", @"--ssl-ca=C:\ca.pem", "--password"], options.BuildClientArguments());
        Assert.Throws<UsageException>(() => options.BuildClientArguments(mariaDb: true));
    }

    [Theory]
    [InlineData("--", "-prahasia")]
    [InlineData("--", "-p\nrahasia")] // read from a file with an empty first line
    [InlineData("--", "-tprahasia")] // short options can be written together
    [InlineData("--", "--password=rahasia")]
    [InlineData("--", "--pass=rahasia")] // MariaDB's client accepts shortened names
    [InlineData("--", "--pa=rahasia")] // this short where it has no --pager
    [InlineData("--", "--PASSWORD=rahasia")] // and ignores the letter case
    [InlineData("--", "--password1=rahasia")]
    [InlineData("--", "--loose-password=rahasia")] // the clients take off such prefixes
    [InlineData("--", "--enable_skip-password=rahasia")] // more than one, too
    [InlineData("-prahasia")] // the "--" forgotten
    [InlineData("--db-password", "rahasia")]
    [InlineData("--api-key", "rahasia")]
    [InlineData("--openai-api-key=rahasia")]
    [InlineData("--db-port", "0")]
    [InlineData("--db-port", "70000")]
    [InlineData("--tls-mode", "apa")]
    [InlineData("--shortcut", "ctrl-c")]
    [InlineData("--shortcut", "g")]
    [InlineData("--db-socket", "x")] // Linux only
    [InlineData("--tidak-ada", "x")]
    [InlineData("--db-user")]
    public void BadArgumentsAreRejectedWithoutRepeatingSecrets(params string[] args)
    {
        var e = Assert.Throws<UsageException>(() => Parse(args));
        Assert.DoesNotContain("rahasia", e.Wording.Id + e.Wording.En);
    }

    [Theory]
    [InlineData("-uapple")]
    [InlineData("-hpusat.contoh.id")]
    [InlineData("-Dshop")]
    [InlineData("-P3307")]
    [InlineData("-vvvp")]
    [InlineData("--password")]
    [InlineData("--skip-password")] // says that there is none
    [InlineData("--connect-expired-password=1")]
    [InlineData("--pager=less")]
    [InlineData("--prompt=\\d> ")]
    [InlineData("--protocol=pipe")]
    public void ArgumentsThatOnlyLookLikeAPasswordPass(string argument) => Assert.Equal([argument], Parse("--", argument).BuildClientArguments());

    [Fact]
    public void TheShortcutIsAControlCharacter()
    {
        Assert.Equal(('\a', "Ctrl+G"), (Parse().Shortcut, Parse().ShortcutName));
        Assert.Equal(('\x0f', "Ctrl+O"), (Parse("--shortcut=CTRL+O").Shortcut, Parse("--shortcut=CTRL+O").ShortcutName));
    }
}

public sealed class ConfigurationTests : IDisposable
{
    private readonly string _path = Path.GetTempFileName();

    public void Dispose() => File.Delete(_path);

    private AppConfig Load(string json, Encoding? encoding = null)
    {
        File.WriteAllText(_path, json, encoding ?? new UTF8Encoding(false));
        return AppConfig.Load(_path);
    }

    [Fact]
    public void ItSuppliesDefaults()
    {
        var options = LaunchOptions.Parse(["--db-user", "budi"], Load("""{ "host": "db.lokal", "port": 3310, "user": "ani", "shortcut": "ctrl-t", "synonyms": { "kuli": "pegawai" } }"""));
        Assert.Equal(("db.lokal", 3310u, "budi", "Ctrl+T", "pegawai"), (options.Connection.Host, options.Connection.Port, options.Connection.User, options.ShortcutName, options.Synonyms["kuli"]));

        options = LaunchOptions.Parse(["--mode=ollama"], Load("""{ "mode": "claude", "models": { "claude": "claude-haiku-5-5" }, "customUrl": "https://contoh.id/v1" }"""));
        Assert.Equal(("ollama", "claude-haiku-5-5", "https://contoh.id/v1"), (options.Mode, options.Ai.Models["claude"], options.Ai.CustomUrl));
        Assert.Equal(new AppConfig(), AppConfig.Load(@"C:\tidak\ada.json"));
    }

    [Theory]
    [InlineData("password")]
    [InlineData("apiKey")]
    [InlineData("openai")]
    [InlineData("socket")] // Linux only
    public void UnknownNamesAreAnErrorThatDoesNotRepeatTheValue(string name)
    {
        var wording = Assert.Throws<UsageException>(() => Load($$"""{ "{{name}}": "rahasia" }""")).Wording;
        Assert.DoesNotContain("rahasia", wording.Id + wording.En);
    }

    /// <summary>Windows PowerShell 5.1 and older versions of Notepad write these.</summary>
    [Fact]
    public void AByteOrderMarkDoesNoHarm()
    {
        Assert.Equal("ani", Load("""{ "user": "ani" }""", new UTF8Encoding(true)).User);
        Assert.Equal("ani", Load("""{ "user": "ani" }""", Encoding.Unicode).User);
    }

    [Theory]
    [InlineData(0x0421, Language.Indonesian)]
    [InlineData(0x0409, Language.English)]
    [InlineData(0x0411, Language.English)]
    public void TheLanguageOfWindowsDecides(ushort languageId, Language expected) => Assert.Equal(expected, AppConfig.LanguageOf(languageId));
}

public sealed class ClientLocatorTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("mpa-cari-");

    public void Dispose() => _folder.Delete(recursive: true);

    /// <summary>An empty file. Nothing here is ever started.</summary>
    private string Place(string file)
    {
        var path = Path.Combine(_folder.FullName, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    private string At(string folder) => Path.Combine(_folder.FullName, folder);

    [Fact]
    public void PathComesFirst()
    {
        string mariaDb = Place(@"a\mariadb.exe"), mysql = Place(@"b c\mysql.exe");
        Place(@"biasa\bin\mysql.exe");
        Assert.Equal(mysql, MysqlClient.Find(null, $"{At("a")};\"{At("b c")}\"", [At("biasa")]));
        Assert.Equal(mariaDb, MysqlClient.Find(null, At("a"), [At("biasa")]));
    }

    [Fact]
    public void ARelativeEntryInPathIsNotTrusted()
    {
        Place(@"a\mysql.exe");
        var before = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = At("a");
            Assert.Throws<UsageException>(() => MysqlClient.Find(null, ".;;a;\\", []));
        }
        finally
        {
            Environment.CurrentDirectory = before;
        }
    }

    [Fact]
    public void ThenTheUsualPlaces()
    {
        string one = Place(@"satu\bin\mysql.exe"), two = Place(@"dua\bin\mariadb.exe");
        Place(@"dua\mysql.exe"); // MySQL Workbench has one here for its own use
        Assert.Equal(one, MysqlClient.Find(null, "", [At("satu"), At("tidak ada")]));
        Assert.Equal(two, MysqlClient.Find(null, "", [At("dua")]));
        var several = Assert.Throws<UsageException>(() => MysqlClient.Find(null, "", [At("satu"), At("dua")])).Wording;
        Assert.All([several.Id, several.En], text =>
        {
            Assert.Contains(one, text);
            Assert.Contains(two, text);
            Assert.Contains("--mysql-path", text);
        });
        Assert.Contains("--mysql-path", Assert.Throws<UsageException>(() => MysqlClient.Find(null, "", [])).Wording.Id);
    }

    [Fact]
    public void ARequestedClientIsAPathOrANameInPath()
    {
        string client = Place(@"a\mysql84.exe"), script = Place(@"a\lain.cmd");
        Assert.Equal(client, MysqlClient.Find(client, "", []));
        Assert.Equal(client, MysqlClient.Find(client[..^4], "", []));
        Assert.Equal(client, MysqlClient.Find(client.Replace('\\', '/'), "", []));
        Assert.Equal(client, MysqlClient.Find("mysql84", At("a"), []));
        Assert.Equal(client, MysqlClient.Find("mysql84.exe", At("a"), []));
        foreach (var bad in new[] { script, "lain.cmd", "lain", At("a"), "mysql85", At(@"a\mysql85.exe") }) // a script would be read by cmd.exe
            Assert.Contains(bad, Assert.Throws<UsageException>(() => MysqlClient.Find(bad, At("a"), [])).Wording.Id);
    }

    [Theory]
    [InlineData("Ver 8.4.13 for Win64 on x86_64 (MySQL Community Server - GPL)", true, false)]
    [InlineData("Ver 8.0.46 for Win64 on x86_64 (MySQL Community Server - GPL)", true, false)]
    [InlineData("Ver 9.1.0 for Win64 on x86_64 (MySQL Community Server - GPL)", true, false)]
    [InlineData("Ver 14.14 Distrib 5.7.44, for Win64 (x86_64)", false, false)]
    [InlineData("Ver 15.1 Distrib 10.4.32-MariaDB, for Win64 (AMD64), source revision c4143f90", false, true)]
    [InlineData("from 11.8.3-MariaDB, client 15.2 for Win64 (AMD64), source revision x", false, true)]
    [InlineData("?", false, false)]
    public void OnlyMySql8AndLaterIsTrustedOnCtrlC(string version, bool clearsLine, bool mariaDb)
    {
        var client = new MysqlClient("x", version);
        Assert.Equal((clearsLine, mariaDb), (client.CtrlCClearsLine, client.IsMariaDb));
    }
}
