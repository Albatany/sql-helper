using System.Diagnostics;
using MySQLPromptAssistant.Database.Connection;

namespace MySQLPromptAssistant.Tests.Shared;

/// <summary>
/// A private MySQL server with its own empty data directory and socket, removed afterwards. It never touches the
/// system's server: option files are ignored and TCP is off. <see cref="SkipReason"/> is set when none can be started.
/// </summary>
public sealed class DisposableMySql : IDisposable
{
    public const string Password = "uji-sandi-lokal"; // exists only inside this throwaway server

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("mpa-");
    private Process? _server;

    public string? SkipReason { get; }
    public string Socket => Path.Combine(_dir.FullName, "s.sock");
    public static string? Client => Find("mysql");
    public ConnectionSettings Settings => new(Socket: Socket);
    public string RootConnection => $"Server={Socket};Protocol=Unix;User ID=root;Database=perusahaan";

    public DisposableMySql()
    {
        var mysqld = Find("mysqld");
        if (mysqld is null || Client is null)
        {
            SkipReason = "mysqld and mysql must both be installed to run tests against a real server";
            return;
        }
        try
        {
            SkipReason = StartServer(mysqld);
        }
        catch
        {
            Dispose(); // a fixture whose constructor fails is not disposed by xUnit
            throw;
        }
    }

    /// <returns>Why the server could not be started, or null.</returns>
    private string? StartServer(string mysqld)
    {
        var data = Path.Combine(_dir.FullName, "data");
        var log = Path.Combine(_dir.FullName, "log");
        string[] common = ["--no-defaults", $"--datadir={data}", $"--log-error={log}"];
        Run(mysqld, [.. common, "--initialize-insecure"]);
        _server = Start(mysqld, [.. common, $"--socket={Socket}", $"--pid-file={_dir.FullName}/pid", "--skip-networking", "--mysqlx=OFF"]);
        for (int i = 0; !TryExecute("SELECT 1"); i++)
        {
            if (_server.HasExited || i > 300)
                return "a private mysqld could not be started: " + (File.Exists(log) ? File.ReadLines(log).LastOrDefault(l => l.Contains("ERROR")) : "no log");
            Thread.Sleep(100);
        }
        var seed = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "schemas", "perusahaan.sql"));
        Execute($"""
            CREATE DATABASE perusahaan; USE perusahaan; {seed}
            CREATE TABLE `jahat
            {(char)27}]0;x` (a INT);
            CREATE VIEW ringkasan AS SELECT nama_pegawai, gaji FROM pegawai;
            CREATE DATABASE kosong;
            CREATE USER 'uji'@'localhost' IDENTIFIED BY '{Password}';
            GRANT ALL ON perusahaan.* TO 'uji'@'localhost'; GRANT ALL ON kosong.* TO 'uji'@'localhost';
            CREATE USER 'tamu'@'localhost' IDENTIFIED BY '{Password}';
            """);
        return null;
    }

    public string Execute(string sql) => Run(Client!, ["--no-defaults", "-uroot", "-S", Socket, "-N", "-B"], sql);

    private bool TryExecute(string sql)
    {
        try
        {
            Execute(sql);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static string? Find(string name) => new[] { "/usr/bin", "/usr/sbin", "/usr/local/bin", "/usr/local/sbin" }
        .Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);

    private static Process Start(string file, string[] args) =>
        Process.Start(new ProcessStartInfo(file, args) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true })!;

    private static string Run(string file, string[] args, string? input = null)
    {
        using var p = Start(file, args);
        var error = p.StandardError.ReadToEndAsync();
        try
        {
            p.StandardInput.Write(input);
            p.StandardInput.Close();
        }
        catch (IOException)
        {
            // It exited before reading its input; the exit code below tells.
        }
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0 ? output : throw new InvalidOperationException($"{file}: {error.Result}");
    }

    public void Dispose()
    {
        if (_server is { HasExited: false })
        {
            _server.Kill();
            _server.WaitForExit();
        }
        _dir.Delete(recursive: true);
    }
}
