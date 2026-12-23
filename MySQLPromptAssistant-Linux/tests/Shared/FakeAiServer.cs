using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MySQLPromptAssistant.Tests.Shared;

/// <summary>
/// A web server on this computer that answers in the documented formats of the AI services.
/// These tests are NOT tests of the real services or of how well a model writes SQL.
/// </summary>
public sealed class FakeAiServer : IDisposable
{
    public sealed record Request(string Method, string Path, WebHeaderCollection Headers, string Text)
    {
        public JsonElement Json => JsonDocument.Parse(Text).RootElement;
    }

    private readonly HttpListener _listener = new();

    public string Address { get; }
    public ConcurrentQueue<Request> Requests { get; } = new();

    /// <summary>Decides the answer; it may take its time.</summary>
    public Func<Request, (int Status, string Body)> Answer { get; set; } = _ => (200, "{}");
    public string? RedirectTo { get; set; }

    public FakeAiServer()
    {
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            Address = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
        }
        _listener.Prefixes.Add(Address + "/");
        _listener.Start();
        _ = Task.Run(Serve);
    }

    private async Task Serve()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                return;
            }
            _ = Task.Run(() => Handle(context));
        }
    }

    private void Handle(HttpListenerContext context)
    {
        try
        {
            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
            var request = new Request(context.Request.HttpMethod, context.Request.RawUrl!, (WebHeaderCollection)context.Request.Headers, reader.ReadToEnd());
            Requests.Enqueue(request);
            var (status, body) = Answer(request);
            context.Response.StatusCode = status;
            if (RedirectTo is not null)
                context.Response.RedirectLocation = RedirectTo;
            context.Response.OutputStream.Write(Encoding.UTF8.GetBytes(body));
            context.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException or InvalidOperationException)
        {
            // The client gave up, or the test is over.
        }
    }

    public static string ChatCompletion(string content) => JsonSerializer.Serialize(new { choices = new[] { new { message = new { role = "assistant", content }, finish_reason = "stop" } } });
    public static string OllamaChat(string content) => JsonSerializer.Serialize(new { message = new { role = "assistant", content }, done = true, done_reason = "stop" });
    public static string OllamaModels(params string[] names) => JsonSerializer.Serialize(new { models = names.Select(name => new { name }) });

    public void Dispose() => _listener.Close();
}
