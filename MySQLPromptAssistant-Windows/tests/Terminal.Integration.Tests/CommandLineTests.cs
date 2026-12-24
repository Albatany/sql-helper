using System.Runtime.InteropServices;
using MySQLPromptAssistant.WindowsTerminal.ConPtyHost;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

public partial class CommandLineTests
{
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CommandLineToArgvW(string line, out int count);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);

    /// <summary>Windows itself splits the line again.</summary>
    private static string[] Split(string line)
    {
        nint list = CommandLineToArgvW(line, out int count);
        try
        {
            return [.. Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(list, i * nint.Size))!)];
        }
        finally
        {
            LocalFree(list);
        }
    }

    public static TheoryData<string[]> Arguments => new()
    {
        new[] { "--host=127.0.0.1", "--user=uji" },
        new[] { "" },
        new[] { "satu dua", "\ttab", "tiga" },
        new[] { "--execute=SELECT \"a b\"", "\"", "\"\"" },
        new[] { @"C:\Program Files\", @"C:\tanpa\", @"\\server\share x\\" },
        new[] { @"a\""b", @"a\\""b c", @"\", @"\\" },
        new[] { "%PATH%", "^&|<>()!", "$(x)", "é中😀" },
    };

    [Theory]
    [MemberData(nameof(Arguments))]
    public void EveryArgumentArrivesAsItIs(string[] arguments) =>
        Assert.Equal(["C:\\Program Files\\klien.exe", .. arguments], Split(CommandLine.Join(["C:\\Program Files\\klien.exe", .. arguments])));

    [Fact]
    public void SimpleArgumentsStayReadable() =>
        Assert.Equal(@"mysql.exe --host=127.0.0.1 ""--user=a b""", CommandLine.Join(["mysql.exe", "--host=127.0.0.1", "--user=a b"]));
}
