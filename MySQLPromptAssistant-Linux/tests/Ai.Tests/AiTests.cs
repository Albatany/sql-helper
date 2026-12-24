using System.Text.Json;
using MySQLPromptAssistant.Core;
using MySQLPromptAssistant.Core.Tests;
using MySQLPromptAssistant.Core.Validation;
using MySQLPromptAssistant.Tests.Shared;

namespace MySQLPromptAssistant.Ai.Tests;

public sealed class AiTests : IDisposable
{
    private const string Key = "kunci-rahasia-123";
    private static readonly AiService OpenAi = AiService.Known.Single(s => s.Name == "openai"), Claude = AiService.Known.Single(s => s.Name == "claude");
    private readonly FakeAiServer _server = new();

    public void Dispose() => _server.Dispose();

    private AiClient Client(AiService service, string? key = Key) => new(service with { Address = new(_server.Address + "/v1/") }, "model-uji", key);
    private AiClient Local(string model = "qwen") => new(AiService.Ollama(_server.Address), model);

    private static Task<string> Ask(AiClient client, params string[] turns) =>
        client.AskAsync("aturan", turns.Length == 0 ? ["halo"] : turns, TestContext.Current.CancellationToken);

    private static Task<AiAnswer> Translate(AiClient client, string request, CheckedSql? previous = null) =>
        AiTranslator.TranslateAsync(client, request, Fixtures.Schema("shop"), previous, Fixtures.Today, TestContext.Current.CancellationToken);

    // ---- what is sent, in each format ----

    [Fact]
    public async Task ChatCompletionsFormat()
    {
        _server.Answer = _ => (200, FakeAiServer.ChatCompletion("jawaban"));
        Assert.Equal("jawaban", await Ask(Client(OpenAi), "satu", "dua", "tiga"));

        var request = Assert.Single(_server.Requests);
        Assert.Equal(("POST", "/v1/chat/completions"), (request.Method, request.Path));
        Assert.Equal("Bearer " + Key, request.Headers["Authorization"]);
        Assert.Equal("application/json", request.Headers["Content-Type"]);
        Assert.Equal("""{"model":"model-uji","messages":[{"role":"system","content":"aturan"},{"role":"user","content":"satu"},{"role":"assistant","content":"dua"},{"role":"user","content":"tiga"}]}""", request.Text);
    }

    [Fact]
    public async Task AnthropicFormat()
    {
        _server.Answer = _ => (200, """{"content":[{"type":"thinking","thinking":""},{"type":"text","text":"jawa"},{"type":"text","text":"ban"}],"stop_reason":"end_turn"}""");
        Assert.Equal("jawaban", await Ask(Client(Claude), "satu"));

        var request = Assert.Single(_server.Requests);
        Assert.Equal(("POST", "/v1/messages"), (request.Method, request.Path));
        Assert.Equal((Key, "2026-10-21", null), (request.Headers["x-api-key"], request.Headers["anthropic-version"], request.Headers["Authorization"]));
        Assert.Equal("""{"model":"model-uji","max_tokens":16000,"system":"aturan","messages":[{"role":"user","content":"satu"}]}""", request.Text);
    }

    [Fact]
    public async Task OllamaFormat()
    {
        _server.Answer = _ => (200, FakeAiServer.OllamaChat("jawaban"));
        Assert.Equal("jawaban", await Ask(Local(), "satu"));

        var request = Assert.Single(_server.Requests);
        Assert.Equal(("POST", "/api/chat", null), (request.Method, request.Path, request.Headers["Authorization"]));
        Assert.Equal("""{"model":"qwen","messages":[{"role":"system","content":"aturan"},{"role":"user","content":"satu"}],"stream":false,"think":false,"truncate":false,"options":{"num_ctx":4096}}""", request.Text);

        await Ask(Local(), new string('x', 60_000));
        Assert.Equal(24576, _server.Requests.Last().Json.GetProperty("options").GetProperty("num_ctx").GetInt32());
        var tooLarge = await Assert.ThrowsAsync<AiException>(() => Ask(Local(), new string('x', 200_000)));
        Assert.Contains("terlalu besar", tooLarge.Wording.Id);
        Assert.Equal(2, _server.Requests.Count); // not sent, because Ollama would leave out a part of the schema
    }

    [Fact]
    public async Task ModelsAreListed()
    {
        _server.Answer = r => (200, r.Path.StartsWith("/api/") ? """{"models":[{"name":"qwen:3b"},{"name":"gemma4:cloud"},{"name":"buatan:latest","remote_host":"https://ollama.com:443"}]}""" : """{"data":[{"id":"models/gemini-b"},{"id":"a\u001b[2J"},{"id":5}]}""");
        Assert.Equal([new("buatan:latest", Cloud: true), new("gemma4:cloud", Cloud: true), new("qwen:3b")], await Local().ModelsAsync(TestContext.Current.CancellationToken));
        Assert.Equal([new("a [2J"), new("gemini-b")], await Client(OpenAi).ModelsAsync(TestContext.Current.CancellationToken));
        await Client(Claude).ModelsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["/api/tags", "/v1/models", "/v1/models?limit=1000"], _server.Requests.Select(r => r.Path));
    }

    // ---- problems ----

    [Theory]
    [InlineData(400, """{"error":{"message":"API key not valid. Please pass a valid API key."}}""", "menolak API key", true)]
    [InlineData(400, """[{"error":{"message":"API key not valid."}}]""", "menolak API key", true)]
    [InlineData(400, """{"error":{"message":"bad kunci-rahasia-123 \u001b[31m here"}}""", "menolak permintaan ini (HTTP 400). bad *** [31m here", false)]
    [InlineData(400, """{"type":"error","error":{"message":"must have data retention enabled"}}""", "Coba :model claude-opus-5-5. must have", false)]
    [InlineData(401, """{"error":{"message":"Incorrect API key provided: kunci-rahasia-123"}}""", "menolak API key", true)]
    [InlineData(402, "{}", "kredit", false)]
    [InlineData(403, """{"error":{"message":"kunci-rahasia-123"}}""", "wilayah", false)]
    [InlineData(404, """{"error":{"message":"no such model"}}""", "Model model-uji tidak ada di Anthropic Claude. Ketik :model untuk melihat yang tersedia. no such model", false)]
    [InlineData(413, "<html>", "terlalu besar", false)]
    [InlineData(429, """{"error":{"message":"slow down"}}""", "Batas pemakaian", false)]
    [InlineData(500, "", "HTTP 500", false)]
    [InlineData(529, """{"error":{"message":"Overloaded"}}""", "HTTP 529). Coba lagi nanti. Overloaded", false)]
    [InlineData(302, "", "HTTP 302", false)]
    public async Task FailuresAreExplainedWithoutTheKey(int status, string body, string expected, bool keyRejected)
    {
        _server.Answer = _ => (status, body);
        var error = await Assert.ThrowsAsync<AiException>(() => Ask(Client(Claude)));
        Assert.Contains(expected, error.Wording.Id);
        Assert.Equal(keyRejected, error.KeyRejected);
        Assert.DoesNotContain(Key, error.ToString() + error.Wording);
        Assert.False(error.Wording.Id.Any(char.IsControl) || error.Wording.En.Any(char.IsControl));
        Assert.Single(_server.Requests);
    }

    [Theory]
    [InlineData("bukan json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"choices":[]}""")]
    [InlineData("""{"choices":[{"message":{"content":null}}]}""")]
    [InlineData("""{"choices":[{"message":{"content":["x"]}}]}""")]
    [InlineData("""{"choices":[{"message":{"content":"\ud83d"}}]}""")]
    [InlineData("""{"choices":{"0":"x"}}""")]
    public async Task StrangeAnswersAreNotUsed(string body)
    {
        _server.Answer = _ => (200, body);
        Assert.Contains("tidak bisa dibaca", (await Assert.ThrowsAsync<AiException>(() => Ask(Client(OpenAi)))).Wording.Id);
    }

    [Theory]
    [InlineData("""{"content":[{"type":"text","text":"SELECT"}],"stop_reason":"max_tokens"}""", "terpotong")]
    [InlineData("""{"content":[],"stop_reason":"refusal"}""", "menolak menjawab")]
    public async Task UnfinishedAnswersAreNotUsed(string body, string expected)
    {
        _server.Answer = _ => (200, body);
        Assert.Contains(expected, (await Assert.ThrowsAsync<AiException>(() => Ask(Client(Claude)))).Wording.Id);
    }

    [Fact]
    public async Task ARedirectDoesNotTakeTheKeyElsewhere()
    {
        using var other = new FakeAiServer();
        _server.RedirectTo = other.Address + "/v1/chat/completions";
        _server.Answer = _ => (307, "");
        await Assert.ThrowsAsync<AiException>(() => Ask(Client(OpenAi)));
        Assert.Empty(other.Requests);
    }

    [Fact]
    public async Task AnEndlessAnswerIsCutOff()
    {
        _server.Answer = _ => (200, new string(' ', 5 << 20));
        Assert.Contains("terlalu besar", (await Assert.ThrowsAsync<AiException>(() => Ask(Client(OpenAi)))).Wording.Id);
    }

    [Fact]
    public async Task WaitingCanBeCancelled()
    {
        using var release = new ManualResetEventSlim();
        using var cancel = new CancellationTokenSource();
        _server.Answer = _ => { release.Wait(10_000); return (200, "{}"); };
        var asking = Client(OpenAi).AskAsync("", ["halo"], cancel.Token);
        while (_server.Requests.IsEmpty)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
        release.Set();
    }

    [Fact]
    public async Task AMissingServiceIsExplained()
    {
        _server.Dispose();
        Assert.Contains("Tidak bisa terhubung ke 127.0.0.1", (await Assert.ThrowsAsync<AiException>(() => Ask(Client(OpenAi)))).Wording.Id);
        var ollama = (await Assert.ThrowsAsync<AiException>(() => Ask(Local()))).Wording;
        Assert.Matches("Ollama (belum terpasang|tidak berjalan)", ollama.Id);
    }

    [Theory]
    [InlineData("ollama", "Ollama tidak berjalan")]
    [InlineData("ollama.exe", "Ollama tidak berjalan")] // Windows
    [InlineData("lain", "Ollama belum terpasang")]
    public async Task AnInstalledOllamaIsFoundInPath(string file, string message)
    {
        _server.Dispose();
        var path = Environment.GetEnvironmentVariable("PATH");
        var folder = Directory.CreateTempSubdirectory("mpa-path-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, file), "");
            Environment.SetEnvironmentVariable("PATH", folder.FullName);
            Assert.StartsWith(message, (await Assert.ThrowsAsync<AiException>(() => Ask(Local()))).Wording.Id);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AMissingLocalModelIsExplained()
    {
        _server.Answer = _ => (404, """{"error":"model 'qwen' not found"}""");
        Assert.Contains("ollama pull qwen", (await Assert.ThrowsAsync<AiException>(() => Ask(Local()))).Wording.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("dua kata")]
    [InlineData("baris\nbaru")]
    [InlineData("kunci–x")]
    public void AKeyThatCannotBeAHeaderIsRefusedWithoutRepeatingIt(string key)
    {
        var error = Assert.Throws<AiException>(() => Client(OpenAi, key));
        Assert.True(error.KeyRejected);
        if (key.Length > 0)
            Assert.DoesNotContain(key, error.ToString());
    }

    // ---- addresses ----

    [Theory]
    [InlineData("https://openrouter.ai/api/v1", "https://openrouter.ai/api/v1/")]
    [InlineData("https://contoh.id/", "https://contoh.id/")]
    [InlineData("http://localhost:1234/v1", "http://localhost:1234/v1/")]
    [InlineData("http://contoh.id/v1", null)] // the key would travel unencrypted
    [InlineData("https://user:sandi@contoh.id/v1", null)]
    [InlineData("https://contoh.id/v1?key=x", null)]
    [InlineData("contoh.id", null)]
    [InlineData("file:///etc/passwd", null)]
    public void CustomAddresses(string address, string? expected)
    {
        if (expected is null)
            Assert.Throws<AiException>(() => AiService.Custom(address));
        else
            Assert.Equal(expected, AiService.Custom(address).Address.AbsoluteUri);
    }

    [Theory]
    [InlineData(null, "http://127.0.0.1:11434/")]
    [InlineData("", "http://127.0.0.1:11434/")]
    [InlineData("0.0.0.0", "http://127.0.0.1:11434/")]
    [InlineData("0.0.0.0:8080", "http://127.0.0.1:8080/")]
    [InlineData(":8080", "http://127.0.0.1:8080/")]
    [InlineData("[::1]", "http://[::1]:11434/")]
    [InlineData("server-ai", "http://server-ai:11434/")]
    [InlineData("server-ai:9000", "http://server-ai:9000/")]
    [InlineData("http://server-ai", "http://server-ai/")]
    [InlineData("https://server-ai/ollama", "https://server-ai/ollama/")]
    [InlineData("ftp://server-ai", null)]
    [InlineData("a b", null)]
    public void OllamaAddresses(string? host, string? expected)
    {
        if (expected is null)
            Assert.Throws<AiException>(() => AiService.Ollama(host));
        else
            Assert.Equal(expected, AiService.Ollama(host).Address.AbsoluteUri);
    }

    // ---- from request to checked SQL ----

    [Theory]
    [InlineData("```sql\nselect name\nfrom customers\n```\nMenampilkan **nama** pelanggan.", "SELECT name FROM customers;", "Menampilkan nama pelanggan.")]
    [InlineData("Ini hasilnya:\n```\nSELECT name FROM customers;\n```", "SELECT name FROM customers;", "Ini hasilnya:")]
    [InlineData("```mysql SELECT name FROM customers", "SELECT name FROM customers;", "")]
    [InlineData("SELECT name FROM customers;", "SELECT name FROM customers;", "")]
    [InlineData("<think>SELECT salah ```sql x```</think>```SQL\nSELECT name FROM customers\n```", "SELECT name FROM customers;", "")]
    [InlineData("```sql\nSELECT name FROM customers\n```\nA\u001b]0;judul\u0007B\u202e\nC", "SELECT name FROM customers;", "A ]0;judul B C")]
    [InlineData("CANNOT: tidak ada tabel cuaca.", null, "tidak ada tabel cuaca.")]
    [InlineData("Saya tidak yakin maksud Anda.", null, "Saya tidak yakin maksud Anda.")]
    public async Task RepliesAreRead(string reply, string? sql, string comment)
    {
        _server.Answer = _ => (200, FakeAiServer.ChatCompletion(reply));
        var answer = await Translate(Client(OpenAi), "nama pelanggan");
        Assert.Equal((sql, comment), (answer.Sql?.SingleLine, answer.Comment));
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task TheModelLearnsTheStructureAndThePreviousQuery()
    {
        _server.Answer = _ => (200, FakeAiServer.ChatCompletion("SELECT name FROM customers"));
        await Translate(Client(OpenAi), "urutkan", new("SELECT id FROM customers;", ""));
        var messages = _server.Requests.Single().Json.GetProperty("messages");
        var instructions = messages[0].GetProperty("content").GetString()!;
        Assert.Contains("Today is Wednesday, 2026-12-23.", instructions);
        Assert.Contains("orders (id int not null, customer_id int, order_date date, status enum('new','paid','shipped','cancelled'), total decimal, primary key (id))", instructions);
        Assert.Contains("primary key (order_id, product_id))", instructions);
        Assert.Contains("orders(customer_id) references customers(id)", instructions);
        Assert.Equal("Previous query:\nSELECT id FROM customers;\n\nRequest: urutkan", messages[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task RefusedSqlGetsOneSecondChance()
    {
        var replies = new Queue<string>(["```sql\nSELECT nama FROM customers\n```", "```sql\nSELECT name FROM customers\n```\nNama pelanggan."]);
        _server.Answer = _ => (200, FakeAiServer.ChatCompletion(replies.Dequeue()));
        Assert.Equal("SELECT name FROM customers;", (await Translate(Client(OpenAi), "nama pelanggan")).Sql!.SingleLine);

        var messages = _server.Requests.Last().Json.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("content").GetString()!).ToArray();
        Assert.Equal(4, messages.Length);
        Assert.Contains("SELECT nama", messages[2]);
        Assert.Contains("There is no column 'nama' in customers.", messages[3]);
    }

    [Fact]
    public async Task SqlThatStaysBadIsRefused()
    {
        _server.Answer = _ => (200, FakeAiServer.ChatCompletion("```sql\nDROP TABLE customers\n```"));
        var refusal = await Assert.ThrowsAsync<RequestException>(() => Translate(Client(OpenAi), "hapus pelanggan"));
        Assert.Equal(DiagnosticCode.UnsafeSql, refusal.Code);
        Assert.Equal(2, _server.Requests.Count);
    }
}
