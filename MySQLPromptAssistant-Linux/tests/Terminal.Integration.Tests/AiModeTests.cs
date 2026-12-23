using MySQLPromptAssistant.Tests.Shared;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>
/// The AI modes with the genuine mysql client, but with a stand-in for the AI service: how the program behaves is tested here,
/// not how well a model writes SQL.
/// </summary>
public sealed class AiModeTests(DisposableMySql server) : RealClient(server), IDisposable
{
    private const string Key = "kunci-uji-lokal";
    private const string Sql = "SELECT nama_pegawai FROM pegawai WHERE kode_bagian = 77";
    private readonly FakeAiServer _ai = new();

    public void Dispose() => _ai.Dispose();

    private AppSession LaunchWith(string mode, Dictionary<string, string>? environment = null)
    {
        StartLog();
        var app = new AppSession(AppSession.App, [.. Arguments, "--mode", mode], environment: environment,
            config: $$"""{ "language": "id", "customUrl": "{{_ai.Address}}/v1" }""");
        LogIn(app);
        return app;
    }

    private void Reply(string content, int milliseconds = 0) => _ai.Answer = _ =>
    {
        Thread.Sleep(milliseconds);
        return (200, FakeAiServer.ChatCompletion(content));
    };

    private static string Block(string sql, string comment = "Pegawai di bagian 77.") => $"```sql\n{sql}\n```\n{comment}";

    [Fact]
    public void SqlFromAModelIsTypedButRunsOnlyAfterEnter()
    {
        Reply(Block(Sql), milliseconds: 1500);
        using var app = LaunchWith("custom model-uji");
        Ask(app, "siapa saja yang ada di bagian 77?");
        app.Expect("Menunggu jawaban, 1 detik. Esc untuk batal.");
        app.Expect("model-uji: Pegawai di bagian 77.");
        app.ExpectLine($"mysql> {Sql};");
        Assert.DoesNotContain(app.Rows, row => row.Contains("Menunggu jawaban"));
        Thread.Sleep(1200);
        Assert.Equal(0, Executed("kode_bagian = 77"));
        app.Send(Enter);
        app.Expect("Empty set");
        Assert.Equal(1, Executed("kode_bagian = 77"));
    }

    [Fact]
    public void ImpatientKeysNeverRunTheSql()
    {
        Reply(Block(Sql), milliseconds: 1200);
        using var app = LaunchWith("custom model-uji");
        app.Send(CtrlG);
        app.Expect("custom ~> ");
        app.Send("bagian 77" + Enter + "sisa tempelan" + Enter);
        // Enter again and again, before, while and shortly after the SQL appears.
        for (int i = 0; i < 20 && app.CurrentLine != $"mysql> {Sql};"; i++)
        {
            Thread.Sleep(100);
            app.Send(Enter);
        }
        app.ExpectLine($"mysql> {Sql};");
        app.Send(Enter);
        Thread.Sleep(300);
        app.Send(Enter);
        Thread.Sleep(1200);
        Assert.Equal(0, Executed("kode_bagian = 77"));
        Assert.Single(_ai.Requests);
        app.Send(Enter);
        app.Expect("Empty set");
    }

    [Theory]
    [InlineData(Escape)]
    [InlineData(CtrlC)]
    public void WaitingCanBeCancelled(string key)
    {
        Reply(Block(Sql), milliseconds: 4000);
        using var app = LaunchWith("custom model-uji");
        Ask(app, "bagian 77");
        app.Expect("Menunggu jawaban");
        app.Send(key);
        app.Expect("Dibatalkan.", seconds: 2);
        app.Expect("custom ~> ");
        app.Send(Escape);
        app.ExpectLine("mysql> ");
        app.Send("SELECT 'bersih' AS x;" + Enter);
        app.Expect("| bersih |");
        Thread.Sleep(4000); // the answer that nobody waits for any more
        app.ExpectLine("mysql> ");
        Assert.Equal(0, Executed("kode_bagian = 77"));
    }

    [Fact]
    public void ARejectedKeyIsAskedForWithoutShowingIt()
    {
        _ai.Answer = r => r.Headers["Authorization"] == "Bearer " + Key ? (200, FakeAiServer.ChatCompletion(Block(Sql)))
            : (401, """{"error":{"message":"Incorrect API key"}}""");
        using var app = LaunchWith("custom model-uji");
        Ask(app, "bagian 77");
        app.Expect("menolak API key");
        app.Expect("API key: ");
        app.Send(Key + Enter);
        app.Expect("API key: " + new string('*', Key.Length));
        app.Expect("Mode custom aktif");
        app.Expect("custom ~> ");
        app.Send(":mode" + Enter);
        app.Expect("Mode sekarang: custom (model-uji)");
        app.Expect("custom ~> ");
        app.Send("bagian 77" + Enter);
        app.ExpectLine($"mysql> {Sql};");
        Assert.DoesNotContain(Key, app.Output);
    }

    [Fact]
    public void RefusedSqlLeavesTheInputLineEmpty()
    {
        Reply(Block("DROP TABLE pegawai", "Selesai."));
        using var app = LaunchWith("custom model-uji");
        Ask(app, "hapus tabel pegawai");
        app.Expect("SQL dari model-uji ditolak, jadi tidak ada yang disisipkan.");
        app.Expect("custom ~> ");
        app.Send(Escape);
        app.ExpectLine("mysql> ");
        app.Send(Enter);
        app.ExpectLine("mysql> ");
        Assert.Equal(0, Executed("DROP"));
        Assert.Equal(2, _ai.Requests.Count);
    }

    /// <summary>The longest line the guard lets through arrives whole; see SqlGuard.MaxLength.</summary>
    [Theory]
    [InlineData(80)]
    [InlineData(200)]
    public void TheLongestSqlIsTypedWhole(ushort columns)
    {
        const string start = "SELECT nama_pegawai FROM pegawai WHERE kota IN (", end = ");";
        var cities = string.Join(", ", Enumerable.Range(1000, 300).Select(i => $"'kota{i}'"));
        var sql = start + cities + ", '" + new string('x', 4000 - start.Length - end.Length - cities.Length - 4) + "'" + end;
        Assert.Equal(4000, sql.Length);
        Reply(Block(sql));
        StartLog();
        using var app = new AppSession(AppSession.App, [.. Arguments, "--mode", "custom model-uji"], columns,
            config: $$"""{ "language": "id", "customUrl": "{{_ai.Address}}/v1" }""");
        LogIn(app);
        Ask(app, "kota yang banyak");
        app.Expect("model-uji: Pegawai di bagian 77.");
        Thread.Sleep(2500);
        Assert.Equal(0, Executed("kota1000"));
        app.Send(Enter);
        app.Expect("Empty set", seconds: 30);
        Assert.Equal(1, Executed(sql[..^1]));
    }

    [Fact]
    public void TheClientCanEndWhileAModelIsAsked()
    {
        Reply(Block(Sql), milliseconds: 5000);
        using var app = LaunchWith("custom model-uji");
        int client = Descendant(app.HelperId, 3);
        Ask(app, "bagian 77");
        app.Expect("Menunggu jawaban");
        System.Diagnostics.Process.Start("/bin/kill", ["-TERM", $"{client}"])!.WaitForExit();
        Assert.NotEqual(0, app.WaitForExit(seconds: 4));
    }

    /// <summary>outer helper → application → inner helper → mysql</summary>
    private static int Descendant(int process, int levels)
    {
        for (; levels > 0; levels--)
            process = int.Parse(File.ReadAllText($"/proc/{process}/task/{process}/children").Split(' ', StringSplitOptions.RemoveEmptyEntries).Single());
        return process;
    }

    // ---- choosing a mode ----

    [Fact]
    public void ModesAreChosenInsideTheAssistant()
    {
        Reply("");
        StartLog();
        using var app = new AppSession(AppSession.App, Arguments, environment: new() { ["ANTHROPIC_API_KEY"] = "kunci-palsu", ["OPENAI_API_KEY"] = "", ["GEMINI_API_KEY"] = "", ["OLLAMA_HOST"] = _ai.Address });
        LogIn(app);
        app.Send(CtrlG);
        app.Expect("nlp ~> ");
        foreach (var (command, answer, prompt) in new[]
        {
            (":mode", "Mode sekarang: nlp", "nlp ~> "),
            (":model", "Mode nlp tidak memakai model AI", "nlp ~> "),
            (":mode apa", "Mode 'apa' tidak ada.", "nlp ~> "),
            (":mode custom", "Isi \"customUrl\" di config.json", "nlp ~> "),
            (":mode claude", "Yang dikirim ke api.anthropic.com:\r\n  permintaan Anda, nama dan tipe kolom, dan SQL terakhir.", "claude ~> "),
            (":mode openai", "Masukkan API key OpenAI", "API key: "),
            ("", "", "claude ~> "), // nothing typed: everything stays as it was
            (":mode nlp", "Tidak ada yang keluar dari komputer ini.", "nlp ~> "),
        })
        {
            app.Send(command + Enter);
            app.Expect(answer);
            app.Expect(prompt);
        }

        _ai.Answer = _ => (200, FakeAiServer.OllamaModels());
        app.Send(":mode ollama" + Enter);
        app.Expect("ollama pull qwen2.5-coder:3b");
        app.Expect("nlp ~> ");
        _ai.Answer = _ => (200, FakeAiServer.OllamaModels("kecil:latest", "besar:70b"));
        app.Send(":mode ollama" + Enter);
        app.Expect("Yang tersedia: besar:70b, kecil:latest");
        app.Expect("nlp ~> ");
        _ai.Answer = r => (200, r.Path == "/api/tags" ? FakeAiServer.OllamaModels("kecil:latest", "awan:cloud") : FakeAiServer.OllamaChat(Block(Sql)));
        app.Send(":mode ollama awan:cloud" + Enter);
        app.Expect("Yang dikirim ke ollama.com:\r\n  permintaan Anda");
        app.Expect("ollama ~> ");
        app.Send(":mode ollama kecil" + Enter);
        app.Expect("Mode ollama aktif, model kecil:latest.");
        app.Expect("Permintaan dan skema hanya dikirim ke 127.0.0.1:");
        app.Expect("ollama ~> ");
        app.Send("bagian 77" + Enter);
        app.ExpectLine($"mysql> {Sql};");
        app.Send(CtrlC);
        app.Expect("mysql> ");

        // The history is shared by all modes.
        Ask(app, ":mode nlp");
        app.Expect("nlp ~> ");
        app.Send("batasi 10 data" + Enter);
        app.Expect("Query terakhir ditulis oleh AI");
        app.Expect("nlp ~> ");
        app.Send(":explain" + Enter);
        app.Expect("kecil:latest: Pegawai di bagian 77.");
        app.Expect("nlp ~> ");
        app.Send("tampilkan semua bagian" + Enter);
        app.ExpectLine("mysql> SELECT * FROM bagian;");
        app.Send(CtrlC);
        app.Expect("mysql> ");
        Ask(app, ":undo");
        app.ExpectLine($"mysql> {Sql};");
    }

    [Fact]
    public void AMissingServiceLeavesTheAssistantUsable()
    {
        _ai.Dispose();
        using var app = LaunchWith("custom model-uji");
        Ask(app, "bagian 77");
        app.Expect("Tidak bisa terhubung ke 127.0.0.1");
        app.Expect("custom ~> ");
        app.Send(":mode nlp" + Enter);
        app.Expect("nlp ~> ");
        app.Send("tampilkan semua bagian" + Enter);
        app.ExpectLine("mysql> SELECT * FROM bagian;");
    }

    [Fact]
    public void WithoutAnIndonesianLocaleTheProgramSpeaksEnglish()
    {
        StartLog();
        using var app = new AppSession(AppSession.App, Arguments, environment: new() { ["LC_ALL"] = "C.UTF-8" }, config: "{}");
        app.Expect("Password of uji for reading the schema");
        app.Send(DisposableMySql.Password + Enter);
        app.Expect("Schema perusahaan: ");
        app.Expect("Enter password: ");
        app.Send(DisposableMySql.Password + Enter);
        app.Expect("mysql> ");
        app.Send("x" + CtrlG);
        app.Expect("The input line may contain text. Press Ctrl+C, then Ctrl+G.");
        app.Send(CtrlC);
        app.Expect("mysql> ");
        Ask(app, ":help");
        app.Expect("show all modes");
        app.Expect("nlp ~> ");
        app.Send("tampilkan pegawai yang belum menikah" + Enter); // from here on it answers in the language of the request
        app.Expect("nlp ~> ");
        app.Send(":history" + Enter);
        app.Expect("Belum ada query.");
    }
}
