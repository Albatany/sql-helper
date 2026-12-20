using MySQLPromptAssistant.Tests.Shared;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>
/// A stand-in for the client: a bash script that uses GNU readline, as MariaDB's client does, and logs every line it receives.
/// These tests are NOT tests of a real MariaDB client.
/// </summary>
public sealed class FakeClientTests(DisposableMySql server) : IClassFixture<DisposableMySql>, IDisposable
{
    private const string CtrlG = "\a", CtrlC = "\x03", Enter = "\r";
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("mpa-fake-");
    private string Log => Path.Combine(_dir.FullName, "log");

    public void Dispose() => _dir.Delete(recursive: true);

    private AppSession Launch(string prompt, params string[] options)
    {
        Assert.SkipWhen(server.SkipReason is not null, server.SkipReason ?? "");
        var script = Path.Combine(_dir.FullName, "klien");
        File.WriteAllText(script, $$"""
            #!/bin/bash
            [ "$1" = --version ] && { echo "mariadb  Ver 15.1 Distrib 10.11.6-MariaDB (tiruan)"; exit; }
            trap 'echo' INT
            echo "argumen: $*"
            while IFS= read -e -r -p "{{prompt}}" line; do
              echo "$line" >> "{{Log}}"
              case "$line" in
                quit) exit 5;;
                spoof) printf '{{prompt}}'; sleep 2; echo;;
                belum) IFS= read -e -r -p '    -> ' line; echo "$line" >> "{{Log}}";;
                *) echo "diterima";;
              esac
            done
            """);
        File.SetUnixFileMode(script, (UnixFileMode)0b111_101_101);
        var app = new AppSession(AppSession.App, ["launch", $"--mysql-path={script}", $"--db-socket={server.Socket}", "--db-user=uji", "--db-name=perusahaan", .. options]);
        app.Expect("membaca skema");
        app.Send(DisposableMySql.Password + Enter);
        app.Expect(prompt);
        return app;
    }

    private string[] Received => File.Exists(Log) ? File.ReadAllLines(Log) : [];

    [Fact]
    public void ReadlineClientWithMariaDbPrompt()
    {
        using var app = Launch("MariaDB [perusahaan]> ", "--", "--user=x", "dua kata", "$(id)");
        Assert.Contains("argumen: --user=x dua kata $(id)", app.Output); // passed as separate arguments, never through a shell
        app.Send(CtrlG);
        app.Expect("asisten> ");
        app.Send("tampilkan semua bagian" + Enter);
        app.ExpectLine("MariaDB [perusahaan]> SELECT * FROM bagian;");
        Thread.Sleep(600);
        Assert.Empty(Received);
        app.Send(Enter);
        app.Expect("diterima");
        Assert.Equal(["SELECT * FROM bagian;"], Received);
        app.Send("quit" + Enter);
        Assert.Equal(5, app.WaitForExit());
    }

    [Fact]
    public void CtrlCIsNotTrustedToClearOtherClients()
    {
        using var app = Launch("MariaDB [perusahaan]> ");
        app.Send("abc" + CtrlC);
        Thread.Sleep(300);
        app.Send(CtrlG);
        app.Expect(@"Ketik \c lalu Enter");
        app.Send(Enter);
        Thread.Sleep(300);
        app.Send(CtrlG);
        app.Expect("asisten> ");
    }

    [Fact]
    public void PromptLookalikeInOutputIsNotTrusted()
    {
        using var app = Launch("mysql> ");
        app.Send("spoof" + Enter);
        app.ExpectLine("mysql> ");
        app.Send(CtrlG);
        app.Expect("sedang sibuk"); // the text matches, but no line editor is active
    }

    [Fact]
    public void ContinuationPromptIsRefused()
    {
        using var app = Launch("mysql> ");
        app.Send("belum" + Enter);
        app.ExpectLine("    -> ");
        app.Send(CtrlG);
        app.Expect("belum selesai");
    }

    [Fact]
    public void CustomPromptNeedsAPattern()
    {
        using (var app = Launch("toko/uji> "))
        {
            app.Send(CtrlG);
            app.Expect("tidak dikenali");
        }
        using (var app = Launch("toko/uji> ", "--prompt-pattern", @"\w+/\w+> ", "--shortcut", "ctrl-t"))
        {
            app.Send("\x14");
            app.Expect("asisten> ");
        }
    }
}
