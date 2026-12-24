using System.Diagnostics;
using System.Text.RegularExpressions;
using MySQLPromptAssistant.WindowsTerminal.ConPtyHost;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>A folder with a stand-in for the client: TestConsole under another name.</summary>
internal sealed partial class FakeClient : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("mpa-tiruan-");
    private readonly EventWaitHandle _go, _reads;

    public FakeClient(string name, string prompt)
    {
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory).Where(f => Path.GetFileName(f) is var n && (n.StartsWith("TestConsole.") || n.StartsWith("MySQLPromptAssistant.") && n.EndsWith(".dll"))))
            File.Copy(file, Path.Combine(_folder.FullName, Path.GetFileName(file)));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestConsole.exe"), Program = Path.Combine(_folder.FullName, name + ".exe"));
        File.WriteAllText(Path.Combine(_folder.FullName, "prompt.txt"), prompt);
        _go = new(false, EventResetMode.ManualReset, _folder.Name);
        _reads = new(false, EventResetMode.ManualReset, _folder.Name + "-membaca");
    }

    public string Program { get; }

    /// <summary>The lines that the client got from its input line.</summary>
    public string[] Received => File.Exists(Path.Combine(_folder.FullName, "log.txt")) ? File.ReadAllLines(Path.Combine(_folder.FullName, "log.txt")) : [];

    /// <summary>The prompt appears a moment before the client reads. On a busy computer a test can be quicker, and the program would refuse the shortcut, rightly.</summary>
    public void WaitUntilItReads() => Assert.True(_reads.WaitOne(40_000), "the client does not read a line");

    /// <summary>Lets the client go on after a command such as "nanti" or "tidur", and returns when it has printed what belongs to it.</summary>
    public void GoOn()
    {
        _go.Set();
        Assert.True(SpinWait.SpinUntil(() => !_go.WaitOne(0), 40_000));
    }

    /// <summary>The running client, from the number that it prints when it starts.</summary>
    public Process Process(IEnumerable<ClientEvent> events, string shown) =>
        System.Diagnostics.Process.GetProcessById(int.Parse(ProcessId().Match(string.Concat(events.OfType<ClientEvent.Output>().Select(o => o.Text)) + shown).Groups[1].Value));

    [GeneratedRegex(@"pid: (\d+)")]
    private static partial Regex ProcessId();

    public void Dispose()
    {
        _go.Dispose();
        _reads.Dispose();
        for (int i = 0; ; i++)
        {
            try
            {
                _folder.Delete(recursive: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 50)
            {
                Thread.Sleep(100); // the program may still be ending
            }
        }
    }
}
