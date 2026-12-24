using System.Diagnostics;
using MySQLPromptAssistant.Tests.Shared;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>
/// The AI modes with the genuine mysql.exe, but with a stand-in for the AI service: how the program behaves is tested here,
/// not how well a model writes SQL.
/// </summary>
public sealed class AiModeTests(DisposableMySql server) : RealClient(server)
{
    private const string Key = "kunci-uji-lokal", CustomPrompt = "custom ~> ", Offer = "Enter: ketik SQL ke mysql. Esc: kembali.";
    private const string Sql = "SELECT nama_pegawai FROM pegawai WHERE kode_bagian = 77";
    private readonly FakeAiServer _ai = new();
    private readonly TaskCompletionSource _told = new();

    public override void Dispose()
    {
        base.Dispose();
        _told.TrySetResult();
        _ai.Dispose();
    }

    private ConsoleSession LaunchWith(string mode, int columns = 120, Window window = Window.KeyEvents) =>
        Launch(columns, window: window, mode: mode, config: $$"""{ "language": "id", "customUrl": "{{_ai.Address}}/v1" }""");

    private void Reply(string content, int milliseconds = 0) => _ai.Answer = _ =>
    {
        Thread.Sleep(milliseconds);
        return (200, FakeAiServer.ChatCompletion(content));
    };

    /// <summary>The answer comes when the test says so. On a busy computer a fixed time can be too short.</summary>
    private void ReplyWhenTold(string content) => _ai.Answer = _ =>
    {
        _told.Task.Wait();
        return (200, FakeAiServer.ChatCompletion(content));
    };

    private static string Block(string sql, string comment = "Pegawai di bagian 77.") => $"```sql\n{sql}\n```\n{comment}";

    /// <summary>The explanation of the model stays on the screen until the user takes the SQL over.</summary>
    private static void TakeOver(ConsoleSession session)
    {
        session.Expect(Offer);
        Thread.Sleep(1100); // nobody can foresee when the answer appears, so Enter means nothing for a second
        session.Type("{Enter}");
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void SqlFromAModelIsTypedButRunsOnlyAfterEnter(Window window)
    {
        ReplyWhenTold(Block(Sql));
        var session = LaunchWith("custom model-uji", window: window);
        var asked = Stopwatch.StartNew();
        Ask(session, "siapa saja yang ada di bagian 77?", CustomPrompt);
        session.ExpectWaiting(1, asked);
        _told.SetResult();
        session.Expect("model-uji: Pegawai di bagian 77.");
        TakeOver(session);
        session.ExpectLine($"mysql> {Sql};");
        Thread.Sleep(700);
        Assert.Equal(0, Executed("kode_bagian = 77"));
        session.Type("{Enter}");
        session.Expect("Empty set");
        Assert.Equal(1, Executed("kode_bagian = 77"));
    }

    [Fact]
    public void ImpatientKeysNeverRunTheSql()
    {
        Reply(Block(Sql), milliseconds: 1200);
        var session = LaunchWith("custom model-uji");
        Open(session, CustomPrompt);
        session.Paste("bagian 77\nsisa tempelan\n");
        for (int i = 0; i < 25; i++) // before, while, and shortly after the answer appears
        {
            Thread.Sleep(100);
            session.Type("{Enter}");
        }
        TakeOver(session);
        session.ExpectLine($"mysql> {Sql};");
        session.Type("{Enter}");
        ConsoleSession.SkipIfLate(session.NotYetAt, 250);
        long first = Environment.TickCount64;
        Thread.Sleep(200);
        session.Type("{Enter}");
        ConsoleSession.SkipIfLate(first, 250);
        Thread.Sleep(700);
        Assert.Equal(0, Executed("kode_bagian = 77"));
        Assert.Single(_ai.Requests);
        session.Type("{Enter}");
        session.Expect("Empty set");
        Assert.Equal(1, Executed("kode_bagian = 77"));
    }

    [Theory]
    [InlineData("{Esc}")]
    [InlineData("{Ctrl+C}")]
    public void WaitingCanBeCancelled(string key)
    {
        ReplyWhenTold(Block(Sql));
        var session = LaunchWith("custom model-uji");
        Ask(session, "bagian 77", CustomPrompt);
        session.Expect("Menunggu jawaban");
        session.Type(key);
        session.Expect("Dibatalkan.");
        session.ExpectLine(CustomPrompt);
        session.Type("{Esc}");
        session.ExpectLine(Prompt);
        Enter(session, "SELECT 'bersih' AS x;");
        _told.SetResult(); // the answer that nobody waits for any more
        Thread.Sleep(1000);
        session.ExpectLine(Prompt);
        Assert.Equal(0, Executed("kode_bagian = 77"));
    }

    [Fact]
    public void ARejectedKeyIsAskedForWithoutShowingIt()
    {
        _ai.Answer = r => r.Headers["Authorization"] == "Bearer " + Key ? (200, FakeAiServer.ChatCompletion(Block(Sql)))
            : (401, """{"error":{"message":"Incorrect API key"}}""");
        var session = LaunchWith("custom model-uji");
        Ask(session, "bagian 77", CustomPrompt);
        session.Expect("menolak API key");
        session.ExpectLine("API key: ");
        session.Type(Key);
        session.ExpectLine("API key: " + new string('*', Key.Length));
        session.Type("{Enter}");
        session.Expect("Mode custom aktif");
        session.ExpectLine(CustomPrompt);
        session.Type(":mode{Enter}");
        session.Expect("Mode sekarang: custom (model-uji)");
        session.ExpectLine(CustomPrompt);
        session.Type("bagian 77{Enter}");
        TakeOver(session);
        session.ExpectLine($"mysql> {Sql};");
        Assert.DoesNotContain(Key, session.Output);
    }

    [Fact]
    public void RefusedSqlLeavesTheInputLineEmpty()
    {
        Reply(Block("DROP TABLE pegawai", "Selesai."));
        var session = LaunchWith("custom model-uji");
        Ask(session, "hapus tabel pegawai", CustomPrompt);
        session.Expect("SQL dari model-uji ditolak, jadi tidak ada yang disisipkan.");
        session.ExpectLine(CustomPrompt);
        session.Type("{Esc}");
        session.ExpectLine(Prompt);
        Enter(session, "");
        Assert.Equal(0, Executed("DROP"));
        Assert.Equal(2, _ai.Requests.Count);
    }

    /// <summary>The longest line the guard lets through arrives whole, also where the window cannot show it whole. See SqlGuard.MaxLength.</summary>
    [Theory]
    [InlineData(40)]
    [InlineData(200)]
    public void TheLongestSqlIsTypedWhole(int columns)
    {
        const string start = "SELECT nama_pegawai FROM pegawai WHERE kota IN (", end = ");";
        var cities = string.Join(", ", Enumerable.Range(1000, 300).Select(i => $"'kota{i}'"));
        var sql = start + cities + ", '" + new string('x', 4000 - start.Length - end.Length - cities.Length - 4) + "'" + end;
        Assert.Equal(4000, sql.Length);
        Reply(Block(sql));
        var session = LaunchWith("custom model-uji", columns);
        Ask(session, "kota yang banyak", CustomPrompt);
        session.Expect("model-uji: Pegawai di bagian");
        Thread.Sleep(1200);
        session.Type("{Enter}");
        session.Wait(s => s.Rows[s.CursorY].EndsWith("');"), "the end of the SQL"); // takes seconds on a busy computer, and until then Enter means nothing
        Thread.Sleep(700);
        Assert.Equal(0, Executed("kota1000"));
        session.Type("{Enter}");
        session.Expect("Empty set");
        Assert.Equal(1, Executed(sql[..^1]));
    }

    [Fact]
    public void TheClientCanEndWhileAModelIsAsked()
    {
        ReplyWhenTold(Block(Sql));
        var session = LaunchWith("custom model-uji");
        var client = Family(session).Single(p => p.ProcessName == "mysql");
        Ask(session, "bagian 77", CustomPrompt);
        session.Expect("Menunggu jawaban");
        client.Kill();
        Assert.NotEqual(0, session.WaitForExit());
    }

    // ---- choosing a mode ----

    [Fact]
    public void ModesAreChosenInsideTheAssistant()
    {
        Reply("");
        var session = Launch(environment: new() { ["ANTHROPIC_API_KEY"] = "kunci-palsu", ["OLLAMA_HOST"] = _ai.Address });
        Open(session);

        void Say(string command, string answer, string prompt)
        {
            session.Type(command + "{Enter}");
            foreach (var line in answer.Split('\n'))
                session.Expect(line);
            session.ExpectLine(prompt);
        }

        Say(":mode", "Mode sekarang: nlp", "nlp ~> ");
        Say(":model", "Mode nlp tidak memakai model AI", "nlp ~> ");
        Say(":mode apa", "Mode 'apa' tidak ada.", "nlp ~> ");
        Say(":mode custom", "Isi \"customUrl\" di config.json", "nlp ~> ");
        Say(":mode claude", "Yang dikirim ke api.anthropic.com:\n  permintaan Anda, nama dan tipe kolom, dan SQL terakhir.", "claude ~> ");
        Say(":mode openai", "Masukkan API key OpenAI", "API key: ");
        Say("", "", "claude ~> "); // nothing typed: everything stays as it was
        Say(":mode nlp", "Tidak ada yang keluar dari komputer ini.", "nlp ~> ");

        _ai.Answer = _ => (200, FakeAiServer.OllamaModels());
        Say(":mode ollama", "ollama pull qwen2.5-coder:3b", "nlp ~> ");
        _ai.Answer = _ => (200, FakeAiServer.OllamaModels("kecil:latest", "besar:70b"));
        Say(":mode ollama", "Yang tersedia: besar:70b, kecil:latest", "nlp ~> ");
        _ai.Answer = r => (200, r.Path == "/api/tags" ? FakeAiServer.OllamaModels("kecil:latest", "awan:cloud") : FakeAiServer.OllamaChat(Block(Sql)));
        Say(":mode ollama awan:cloud", "Yang dikirim ke ollama.com:", "ollama ~> ");
        Say(":mode ollama kecil", "Mode ollama aktif, model kecil:latest.\nPermintaan dan skema hanya dikirim ke 127.0.0.1:", "ollama ~> ");
        session.Type("bagian 77{Enter}");
        TakeOver(session);
        session.ExpectLine($"mysql> {Sql};");
        Thread.Sleep(100); // a key right after Enter would pass for the rest of a paste
        session.Type("{Ctrl+C}");
        session.ExpectLine(Prompt);

        // The history is shared by all modes.
        Open(session, "ollama ~> ");
        Say(":mode nlp", "Mode nlp aktif", "nlp ~> ");
        Say("batasi 10 data", "Query terakhir ditulis oleh AI", "nlp ~> ");
        Say(":explain", "kecil:latest: Pegawai di bagian 77.", "nlp ~> ");
        session.Type("tampilkan semua bagian{Enter}");
        session.ExpectLine("mysql> SELECT * FROM bagian;");
        Thread.Sleep(100);
        session.Type("{Ctrl+C}");
        session.ExpectLine(Prompt);
        Ask(session, ":undo");
        session.ExpectLine($"mysql> {Sql};");
        Assert.Equal(0, Executed("kode_bagian = 77"));
    }

    [Fact]
    public void AMissingServiceLeavesTheAssistantUsable()
    {
        _ai.Dispose();
        var session = LaunchWith("custom model-uji");
        Ask(session, "bagian 77", CustomPrompt);
        session.Expect("Tidak bisa terhubung ke 127.0.0.1");
        session.ExpectLine(CustomPrompt);
        session.Type(":mode nlp{Enter}");
        session.ExpectLine("nlp ~> ");
        session.Type("tampilkan semua bagian{Enter}");
        session.ExpectLine("mysql> SELECT * FROM bagian;");
    }
}
