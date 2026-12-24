using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MySQLPromptAssistant.WindowsTerminal.TerminalOutput;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>
/// What a pseudoconsole sends. The recordings are of mysql.exe 8.0.46 in windows of 20 rows; the number in the name is the width.
/// "old" is the console inside Windows 11 build 26300, "new" the one inside Windows Terminal 1.25.
/// </summary>
public class ClientOutputTests
{
    private readonly StringBuilder _shown = new();
    private readonly List<string> _replies = [];
    private readonly List<string> _lines = [];
    private readonly ClientLines _model;
    private readonly ClientOutput _output;
    private int _rowsLeft;

    public ClientOutputTests() : this(80, 20) { }

    private ClientOutputTests(int columns, int rows)
    {
        _model = new(columns, rows);
        _model.LinePrinted += _lines.Add;
        _model.RowLeft += () => _rowsLeft++;
        // The cursor is where the text that was shown so far has left it.
        _output = new(_model, s => _shown.Append(s), _replies.Add, () => (1, _shown.Length + 1));
    }

    [Fact]
    public void OrdinaryOutputIsShownUnchanged()
    {
        const string text = "\e[31mmerah\e[0m\r\n\e[?25l\e[5;1Hx\e[?25h\e]0;judul\a\e]0;judul\e\\\e(B\e[?1049hé中😀\e[?1049l\a\t\b";
        _output.Feed(text);
        Assert.Equal(text, _shown.ToString());
        Assert.Empty(_replies);
    }

    /// <summary>These are requests of the client's console to this program. The user's terminal must not see them.</summary>
    [Theory]
    [InlineData("\e[?9001h")]
    [InlineData("\e[?9001l")]
    [InlineData("\e[?1004h")]
    [InlineData("\e[?1004l")]
    [InlineData("\e[1t")]
    public void RequestsOfTheConsoleAreNotPassedOn(string request)
    {
        _output.Feed("a" + request + "b");
        Assert.Equal("ab", _shown.ToString());
        Assert.Empty(_replies);
    }

    [Fact]
    public void QuestionsAreAnswered()
    {
        _output.Feed("abc\e[6nde\e[c");
        Assert.Equal("abcde", _shown.ToString());
        Assert.Equal(["\e[1;4R", "\e[?61c"], _replies);
    }

    [Fact]
    public void TheConsoleAsksForWin32InputMode()
    {
        Assert.False(_output.Win32Input);
        _output.Feed("\e[?9001h");
        Assert.True(_output.Win32Input);
        _output.Feed("\e[?9001l");
        Assert.False(_output.Win32Input);
    }

    [Fact]
    public void SequencesMayBeSplitAnywhere()
    {
        foreach (char c in "a\e[?9001hb\e[6nc\e[31md\e]0;ju\adul")
            _output.Feed(c.ToString());
        Assert.Equal("abc\e[31md\e]0;ju\adul", _shown.ToString());
        Assert.Single(_replies);
        Assert.True(_output.Win32Input);
    }

    [Fact]
    public void LeavingTheRowIsNoticed()
    {
        _output.Feed("mysql> SELECT 1;\e[1;5H\e[K");
        Assert.Equal(0, _rowsLeft);
        _output.Feed("\r\n");
        Assert.Equal(1, _rowsLeft);
        _output.Feed("\e[7;1H");
        Assert.Equal(2, _rowsLeft);
        for (int i = 0; i < 30; i++)
            _output.Feed("\r\n"); // the last row stays the last row, but its contents move up
        Assert.Equal(32, _rowsLeft);
    }

    // ---- lines of the client ----

    private static string[] Recording(string name) =>
        [.. File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Recordings", name + ".jsonl")).Select(l => JsonSerializer.Deserialize<string>(l)!)];

    private static readonly string[] Important =
    [
        "ERROR 1054 (42S22): Unknown column 'salah' in 'field list'",
        "ERROR 1146 (42S02): Table 'perusahaan.tabel_yang_tidak_pernah_ada_di_sini' doesn't exist",
        "ERROR 1064 (42000): You have an error in your SQL syntax; check the manual that corresponds to your MySQL server version for the right syntax to use near 'SELEC 1' at line 1",
        "ERROR 1054 (42S22): Unknown column '数据' in 'field list'",
        "Database changed",
        "ERROR 1054 (42S22): Unknown column 'salah' in 'field list'",
    ];

    [Theory]
    [InlineData("old", 30)]
    [InlineData("old", 41)]
    [InlineData("old", 62)]
    [InlineData("old", 100)]
    [InlineData("new", 30)]
    [InlineData("new", 41)]
    [InlineData("new", 62)]
    [InlineData("new", 100)]
    public void ErrorLinesAreWholeInANarrowWindow(string console, int columns)
    {
        foreach (bool reportAtEveryChunk in new[] { false, true })
        {
            var t = new ClientOutputTests(columns, 20);
            foreach (var chunk in Recording($"{console}-{columns}"))
            {
                t._output.Feed(chunk);
                if (reportAtEveryChunk && t._model is var m)
                    m.Report();
            }
            t._model.Report();
            Assert.Equal(Important, t._lines.Where(l => l.StartsWith("ERROR") || l.StartsWith("Database")));
            Assert.DoesNotMatch(new Regex(@"\e\[(\?9001|\?1004|6n|c|1t)"), t._shown.ToString());
            Assert.Contains("Budi Santoso", t._shown.ToString());
        }
    }

    [Fact]
    public void LinesThatScrolledAwayAreReportedInOrder()
    {
        var expected = Enumerable.Range(1, 100).Select(i => $"baris {i}{(i % 7 == 0 ? new string('x', 200) : "")}").ToList();
        foreach (var line in expected)
            _output.Feed(line + "\r\n");
        _model.Report();
        Assert.Equal(expected, _lines.Where(l => l.Length > 0));
    }

    [Fact]
    public void ALineIsReportedOnce()
    {
        _output.Feed("Database changed\r\nmysql> ");
        _model.Report();
        _model.Report();
        _output.Feed("\e[H\e[KDatabase changed\r\nmysql> \e[1;1HDatabase changed\r\nmysql> "); // the console paints its rows again
        _model.Report();
        Assert.Equal(["Database changed"], _lines);
    }

    [Fact]
    public void TheLineOfTheCursorIsNotFinished()
    {
        _output.Feed("ERROR 1054 (42S22): Unknown col");
        _model.Report();
        Assert.Empty(_lines);
        _output.Feed("umn\r\n");
        _model.Report();
        Assert.Equal(["ERROR 1054 (42S22): Unknown column"], _lines);
    }

    [Fact]
    public void ARepaintAfterANewSizeIsNotNews()
    {
        _output.Feed("Database changed\r\nmysql> ");
        _model.Report();
        _model.Resize(60, 25);
        _output.Feed("\e[HDatabase changed\e[K\r\nmysql> ");
        _model.Report();
        Assert.Equal(["Database changed"], _lines);

        _model.NewCommand();
        _output.Feed("USE lain;\r\nDatabase changed\r\nmysql> ");
        _model.Report();
        Assert.Equal(2, _lines.Count(l => l == "Database changed"));
    }

    [Fact]
    public void FullScreenProgramsPrintNoLines()
    {
        _output.Feed("satu\r\n\e[?1049h\e[HERROR 1054 (42S22): di dalam berkas log\r\n\e[?1049ldua\r\n");
        _model.Report();
        Assert.Equal(["satu", "dua"], _lines);
    }

    /// <summary>A client can print one line of many megabytes.</summary>
    [Fact]
    public void AnEndlessLineIsCutOff()
    {
        for (int i = 0; i < 3000; i++)
            _output.Feed(new string('x', 1000));
        _output.Feed("\r\nDatabase changed\r\n");
        _model.Report();
        Assert.Equal(2, _lines.Count);
        Assert.InRange(_lines[0].Length, 1000, 10_000);
        Assert.Equal("Database changed", _lines[1]);
    }
}
