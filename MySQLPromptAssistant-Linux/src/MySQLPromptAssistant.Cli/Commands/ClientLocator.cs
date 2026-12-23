using System.Diagnostics;
using System.Text.RegularExpressions;
using MySQLPromptAssistant.Cli.Configuration;

namespace MySQLPromptAssistant.Cli.Commands;

public sealed partial record MysqlClient(string Path, string Version)
{
    /// <summary>MySQL 8 and later discard the input line on Ctrl+C (tested with 8.4). Other clients are not assumed to.</summary>
    public bool CtrlCClearsLine => MySql8().IsMatch(Version);
    public bool IsMariaDb => Version.Contains("MariaDB");

    [GeneratedRegex(@"Ver ([89]|\d\d)\.\d+\.\d+(?!.*(Distrib|MariaDB))")]
    private static partial Regex MySql8();

    public static MysqlClient Locate(string? requested)
    {
        var path = requested is null ? Search("mysql") ?? Search("mariadb") : requested.Contains('/') ? System.IO.Path.GetFullPath(requested) : Search(requested);
        if (path is null || !File.Exists(path))
        {
            throw requested is null
                ? new UsageException("Klien mysql atau mariadb tidak ditemukan di PATH. Pasang paket default-mysql-client, atau pakai --mysql-path.",
                    "No mysql or mariadb client was found in PATH. Install the package default-mysql-client, or use --mysql-path.")
                : new UsageException($"Klien '{requested}' tidak ditemukan.", $"The client '{requested}' was not found.");
        }
        try
        {
            using var p = Process.Start(new ProcessStartInfo(path, ["--version"]) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true })!;
            p.StandardInput.Close();
            var version = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000))
            {
                p.Kill();
                return new(path, "?");
            }
            var line = version.Result.Trim().Split('\n')[0];
            return new(path, line.StartsWith(path) ? line[path.Length..].Trim() : line);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new UsageException($"Klien '{path}' tidak bisa dijalankan: {e.Message}", $"The client '{path}' cannot be started: {e.Message}");
        }
    }

    private static string? Search(string name) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':')
        .Where(System.IO.Path.IsPathRooted).Select(d => System.IO.Path.Combine(d, name)).FirstOrDefault(File.Exists);
}
