using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Win32.SafeHandles;
using MySQLPromptAssistant.Database.Connection;
using MySQLPromptAssistant.WindowsCli.Commands;
using MySQLPromptAssistant.WindowsCli.Configuration;
using MySQLPromptAssistant.WindowsTerminal.NativeMethods;

namespace MySQLPromptAssistant.Tests.Shared;

/// <summary>
/// A private MySQL server with its own empty data directory and port, removed afterwards. It never touches a server of this
/// computer: option files are ignored and only this port is opened. <see cref="SkipReason"/> is set when none can be started.
/// </summary>
public sealed class DisposableMySql : IDisposable
{
    public const string Password = "uji-sandi-lokal"; // exists only inside this throwaway server

    private static readonly Lazy<(string? Path, string? Problem)> Found = new(() =>
    {
        try
        {
            var client = MysqlClient.Locate(null);
            return client.IsMariaDb ? (null, "the client is MariaDB's, and these tests can only start a server of MySQL") : (client.Path, null);
        }
        catch (UsageException e)
        {
            return (null, e.Message);
        }
    });

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("mpa-server-");
    private readonly SafeFileHandle _job = Kernel32.CreateKillOnCloseJob(); // the server ends with the tests, even if they are killed
    private Process? _server;

    public string? SkipReason { get; }
    public static string? Client => Found.Value.Path;
    public int Port { get; } = FreePort();
    public ConnectionSettings Settings => new(Port: (uint)Port);
    public string RootConnection => $"Server=127.0.0.1;Port={Port};User ID=root;Database=perusahaan";

    public DisposableMySql()
    {
        var mysqld = Client is null ? null : Path.Combine(Path.GetDirectoryName(Client)!, "mysqld.exe");
        if (!File.Exists(mysqld))
        {
            SkipReason = Found.Value.Problem ?? $"there is no {mysqld}, and the tests against a real server need one";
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

    public static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port; // from the range for temporary use, so never 3306
    }

    /// <returns>Why the server could not be started, or null.</returns>
    private string? StartServer(string mysqld)
    {
        string log = Path.Combine(_dir.FullName, "log"), ready = Path.Combine(_dir.FullName, "pid");
        string[] common = ["--no-defaults", $"--datadir={Path.Combine(_dir.FullName, "data")}", $"--log-error={log}"];
        Run(mysqld, [.. common, "--initialize-insecure"]);
        // Without --no-monitor there are two processes. Without the performance schema it needs half the memory.
        _server = Start(mysqld, [.. common, $"--port={Port}", $"--pid-file={ready}", "--bind-address=127.0.0.1", "--mysqlx=OFF", "--no-monitor", "--performance-schema=OFF"]);
        Kernel32.AssignProcessToJobObject(_job, _server.SafeHandle);
        for (int i = 0; !File.Exists(ready) || !TryExecute("SELECT 1"); i++)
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

    public string Execute(string sql) => Run(Client!, ["--no-defaults", "-uroot", "-h127.0.0.1", $"-P{Port}", "--default-character-set=utf8mb4", "-N", "-B"], sql).Replace("\r\n", "\n");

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

    private static Process Start(string file, string[] args)
    {
        var utf8 = new UTF8Encoding(false);
        return Process.Start(new ProcessStartInfo(file, args)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8, CreateNoWindow = true,
        })!;
    }

    private static string Run(string file, string[] args, string? input = null)
    {
        using var p = Start(file, args);
        // Read from the start: a pipe of Windows holds 4 KB, and a client that cannot write does not read either.
        Task<string> error = p.StandardError.ReadToEndAsync(), output = p.StandardOutput.ReadToEndAsync();
        try
        {
            p.StandardInput.Write(input);
            p.StandardInput.Close();
        }
        catch (IOException)
        {
            // It exited before reading its input; the exit code below tells.
        }
        p.WaitForExit();
        return p.ExitCode == 0 ? output.Result : throw new InvalidOperationException($"{file}: {error.Result}");
    }

    public void Dispose()
    {
        if (_server is { HasExited: false })
        {
            _server.Kill();
            _server.WaitForExit();
        }
        _job.Dispose();
        for (int i = 0; ; i++)
        {
            try
            {
                _dir.Delete(recursive: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 50)
            {
                Thread.Sleep(100); // Windows can hold the files a little longer than the process
            }
        }
    }
}
