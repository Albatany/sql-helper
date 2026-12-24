using System.Diagnostics;
using System.Text.RegularExpressions;
using MySQLPromptAssistant.WindowsCli.Configuration;
using static System.IO.Path;

namespace MySQLPromptAssistant.WindowsCli.Commands;

public sealed partial record MysqlClient(string Path, string Version)
{
    /// <summary>MySQL 8 and later discard the input line on Ctrl+C (tested with 8.0). Other clients are not assumed to.</summary>
    public bool CtrlCClearsLine => MySql8().IsMatch(Version);
    public bool IsMariaDb => Version.Contains("MariaDB");

    [GeneratedRegex(@"Ver ([89]|\d\d)\.\d+\.\d+(?!.*(Distrib|MariaDB))")]
    private static partial Regex MySql8();

    public static MysqlClient Locate(string? requested)
    {
        var path = Find(requested, Environment.GetEnvironmentVariable("PATH") ?? "", UsualPlaces());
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
            var line = version.Result.Trim().Split('\n')[0].Trim();
            return new(path, line.StartsWith(path) ? line[path.Length..].Trim() : line);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new UsageException($"Klien '{path}' tidak bisa dijalankan: {e.Message}", $"The client '{path}' cannot be started: {e.Message}");
        }
    }

    private static IEnumerable<string> UsualPlaces()
    {
        static string[] Folders(string parent, string pattern) => Directory.Exists(parent) ? Directory.GetDirectories(parent, pattern) : [];
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return [.. Folders(Combine(programs, "MySQL"), "*"), .. Folders(programs, "MariaDB *"), @"C:\xampp\mysql", .. Folders(@"C:\laragon\bin\mysql", "*"), .. Folders(@"C:\wamp64\bin\mysql", "*")];
    }

    /// <param name="usualPlaces">Folders with a client in their folder "bin".</param>
    internal static string Find(string? requested, string path, IEnumerable<string> usualPlaces)
    {
        // Only a program: Windows would give a script to cmd.exe, which reads the arguments in its own way.
        static string Exe(string name) => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe";
        // A relative entry, for example ".", would start whatever lies in the current folder.
        string? InPath(string name) => path.Split(';').Select(d => d.Trim(' ', '"')).Where(IsPathFullyQualified).Select(d => Combine(d, Exe(name))).FirstOrDefault(File.Exists);

        if (requested is not null)
        {
            var file = requested.AsSpan().ContainsAny('\\', '/', ':') ? GetFullPath(Exe(requested)) : InPath(requested);
            return File.Exists(file) ? file : throw new UsageException($"Klien '{requested}' tidak ditemukan. Yang dicari adalah berkas .exe.", $"The client '{requested}' was not found. It must be an .exe file.");
        }
        if ((InPath("mysql") ?? InPath("mariadb")) is { } found)
            return found;
        var others = usualPlaces.Select(d => new[] { "mysql.exe", "mariadb.exe" }.Select(f => Combine(d, "bin", f)).FirstOrDefault(File.Exists)).OfType<string>().ToList();
        return others switch
        {
            [var only] => only,
            [] => throw new UsageException("mysql.exe atau mariadb.exe tidak ditemukan di PATH maupun di folder yang biasa. Pasang klien MySQL, atau tunjukkan letaknya dengan --mysql-path.",
                "No mysql.exe or mariadb.exe was found in PATH or in the usual folders. Install the MySQL client, or say where it is with --mysql-path."),
            _ => throw new UsageException($"Ada beberapa klien. Pilih salah satu dengan --mysql-path:\n  {string.Join("\n  ", others)}",
                $"There are several clients. Choose one with --mysql-path:\n  {string.Join("\n  ", others)}"),
        };
    }
}
