using MySQLPromptAssistant.Core.ErrorAssistance;
using MySQLPromptAssistant.Core.QueryContext;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.SqlBuilder;
using MySQLPromptAssistant.Core.Tokenization;
using MySQLPromptAssistant.Core.Validation;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.Tests;

public class EngineTests
{
    private static readonly DatabaseSchema Perusahaan = Fixtures.Schema("perusahaan");
    private static string? Sql(Interpretation i) => i.Query is null ? null : SqlSerializer.ToSingleLine(i.Query);

    // ---- numbers ----

    [Theory]
    [InlineData("5.000.000", 5000000)]
    [InlineData("5.000", 5000)]
    [InlineData("3.5", 3.5)]
    [InlineData("-7", -7)]
    [InlineData("Rp5.000", 5000)]
    public void Numbers(string text, double expected) =>
        Assert.Equal((decimal)expected, Assert.Single(Tokenizer.Tokenize(text)).Number);

    [Theory]
    [InlineData("gaji > 2,5 juta", "2500000")]
    [InlineData("gaji > 1 miliar 200 juta", "1200000000")]
    [InlineData("gaji > 750rb", "750000")]
    [InlineData("gaji > 5 jt", "5000000")]
    [InlineData("gaji > 5.5", "5.5")]
    public void MultiplierWords(string condition, string expected) =>
        Assert.Equal($"SELECT * FROM pegawai WHERE gaji > {expected};", Sql(Fixtures.Session("perusahaan").Interpret("tampilkan pegawai dengan " + condition)));

    [Fact]
    public void CommaWithoutMultiplierSeparatesValues() =>
        Assert.Equal("SELECT * FROM pegawai WHERE kode_bagian IN (1, 2, 3);",
            Sql(Fixtures.Session("perusahaan").Interpret("tampilkan pegawai dengan kode bagian in 1,2,3")));

    // ---- escaping ----

    [Theory]
    [InlineData("'x'' OR 1=1 -- '", "'x'' OR 1=1 -- '")]
    [InlineData("\"x' OR '1'='1\"", "'x'' OR ''1''=''1'")]
    [InlineData(@"'a\'", @"'a\\'")]
    [InlineData("'; DROP TABLE pegawai; --'", "'; DROP TABLE pegawai; --'")]
    public void ValuesStayInsideTheirQuotes(string typed, string literal) =>
        Assert.Equal($"SELECT * FROM pegawai WHERE nama_pegawai = {literal};",
            Sql(Fixtures.Session("perusahaan").Interpret($"tampilkan pegawai yang nama pegawai = {typed}")));

    [Theory]
    [InlineData("gaji", "gaji")]
    [InlineData("order", "`order`")]
    [InlineData("nama kolom", "`nama kolom`")]
    [InlineData("a`b", "`a``b`")]
    [InlineData("1abc", "`1abc`")]
    public void IdentifiersAreQuotedWhenNeeded(string name, string expected) =>
        Assert.Equal(expected, SqlSerializer.Identifier(name));

    [Fact]
    public void ControlCharactersInValuesAreRefused()
    {
        var query = new SelectQuery([new(new Star())], new("pegawai"), [],
            new ComparisonExpression(new ColumnRef("pegawai", "kota"), ComparisonOperator.Equal, new StringLiteral("a\nDROP")));
        Assert.Throws<ArgumentException>(() => SqlSerializer.ToSingleLine(query));
    }

    // ---- relationships ----

    [Fact]
    public void CompositeForeignKeyJoinsOnEveryColumn()
    {
        var schema = new DatabaseSchema("x",
            [new("a", [new("k1", "int"), new("k2", "int"), new("isi", "text")]), new("b", [new("k1", "int", PrimaryKey: true), new("k2", "int", PrimaryKey: true), new("judul", "text")])],
            [new("fk", "a", "b", [("k1", "k1"), ("k2", "k2")])]);
        var session = new AssistantSession(Fixtures.Vocabulary);
        session.UseSchema(schema);
        Assert.Equal("SELECT a.isi, b.judul FROM a INNER JOIN b ON a.k1 = b.k1 AND a.k2 = b.k2;", Sql(session.Interpret("tampilkan isi, judul")));
    }

    // ---- the validator does not rely on the parser ----

    [Fact]
    public void ValidatorRejectsWhatTheSchemaDoesNotSupport()
    {
        static ColumnRef C(string t, string c) => new(t, c);
        static SelectItem[] I(params Expression[] e) => [.. e.Select(x => new SelectItem(x))];
        var join = new JoinClause(JoinType.Inner, new("bagian"), [(C("pegawai", "id_pegawai"), C("bagian", "kode_bagian"))]);
        var gaji = C("pegawai", "gaji");
        var bad = new (SelectQuery Query, DiagnosticCode Code)[]
        {
            (new(I(new Star()), new("mobil"), []), DiagnosticCode.UnknownTable),
            (new(I(C("pegawai", "warna")), new("pegawai"), []), DiagnosticCode.UnknownColumn),
            (new(I(C("bagian", "nama_bagian")), new("pegawai"), []), DiagnosticCode.UnknownTable),
            (new(I(new Star()), new("pegawai"), [join]), DiagnosticCode.NoRelationship),
            (new(I(gaji), new("pegawai"), [], new ComparisonExpression(gaji, ComparisonOperator.Equal, new StringLiteral("x"))), DiagnosticCode.InvalidValue),
            (new(I(gaji), new("pegawai"), [], new ComparisonExpression(new AggregateExpression(AggregateFunction.Avg, gaji), ComparisonOperator.Equal, new NumberLiteral(1))), DiagnosticCode.InvalidGrouping),
            (new(I(gaji, new AggregateExpression(AggregateFunction.Count, new Star())), new("pegawai"), []), DiagnosticCode.InvalidGrouping),
            (new(I(gaji), new("pegawai"), [], Limit: new(0)), DiagnosticCode.InvalidValue),
            (new(I(gaji), new("pegawai"), [], OrderBy: [new(C("pegawai", "kota"), false)], Distinct: true), DiagnosticCode.InvalidGrouping),
        };
        foreach (var (query, code) in bad)
            Assert.Equal(code, Assert.Throws<RequestException>(() => QueryValidator.Validate(query, Perusahaan)).Code);
    }

    // ---- session ----

    [Fact]
    public void ManualEditBlocksFollowUpsButNotNewQueries()
    {
        var session = Fixtures.Session("perusahaan");
        session.Interpret("tampilkan semua pegawai");
        session.MarkEdited();
        Assert.Equal(DiagnosticCode.StaleContext, session.Interpret("batasi 10 data").Code);
        Assert.NotNull(session.Interpret("tampilkan semua bagian").Query);
        Assert.Equal("SELECT * FROM bagian LIMIT 2;", Sql(session.Interpret("batasi 2 data")));
    }

    [Fact]
    public void UndoWalksBackAndStops()
    {
        var session = Fixtures.Session("perusahaan");
        session.Interpret("tampilkan semua pegawai");
        session.Interpret("batasi 10 data");
        Assert.Equal("SELECT * FROM pegawai;", Sql(session.Undo()));
        Assert.Equal(DiagnosticCode.NoContext, session.Undo().Code);
        Assert.Equal("SELECT * FROM pegawai;", SqlSerializer.ToSingleLine(session.Last!));
    }

    [Fact]
    public void FailedRequestKeepsTheLastQuery()
    {
        var session = Fixtures.Session("perusahaan");
        session.Interpret("tampilkan semua pegawai");
        Assert.Null(session.Interpret("tambahkan kondisi xyz lebih dari 2").Query);
        Assert.Equal("SELECT * FROM pegawai LIMIT 3;", Sql(session.Interpret("batasi 3 data")));
    }

    [Fact]
    public void HistoryIsBoundedAndClearedForAnotherDatabase()
    {
        var session = Fixtures.Session("perusahaan");
        for (int i = 1; i <= 30; i++)
            session.Interpret($"tampilkan {i} data pegawai");
        Assert.Equal(20, session.History.Count);
        session.UseSchema(Perusahaan);
        Assert.Equal(20, session.History.Count);
        session.UseSchema(Fixtures.Schema("toko"));
        Assert.Empty(session.History);
        Assert.Equal(DiagnosticCode.NoContext, session.Interpret("batasi 3 data").Code);
    }

    [Fact]
    public void WithoutASchemaNothingIsGenerated() =>
        Assert.Equal(DiagnosticCode.NoContext, new AssistantSession(Fixtures.Vocabulary).Interpret("tampilkan pegawai").Code);

    [Fact]
    public void UserSynonymsAreApplied()
    {
        var session = new AssistantSession(VocabularyData.Load(new Dictionary<string, string> { ["kuli"] = "pegawai", ["cuan"] = "gaji" }));
        session.UseSchema(Perusahaan);
        Assert.Equal("SELECT nama_pegawai, gaji FROM pegawai;", Sql(session.Interpret("tampilkan nama kuli dan cuan")));
    }

    [Fact]
    public void ExplanationNamesEveryPart()
    {
        var session = Fixtures.Session("perusahaan");
        var query = session.Interpret("tampilkan nama pegawai dan nama bagian yang gajinya di atas 5 juta urutkan berdasarkan gaji tertinggi batasi 3 data").Query!;
        var text = QueryExplainer.Explain(query);
        foreach (var part in new[] { "pegawai.nama_pegawai", "bagian", "kode_bagian", "5000000", "gaji (besar ke kecil)", "3 baris" })
            Assert.Contains(part, text);
    }

    // ---- error assistance ----

    [Theory]
    [InlineData("ERROR 1054 (42S22): Unknown column 'gji' in 'field list'", "'gaji'")]
    [InlineData("ERROR 1146 (42S02): Table 'perusahaan.pegawa' doesn't exist", "'pegawai'")]
    [InlineData("ERROR 1049 (42000): Unknown database 'x'", "SHOW DATABASES")]
    [InlineData("ERROR 1064 (42000) at line 1: You have an error in your SQL syntax; check the manual", "penulisan SQL")]
    [InlineData("ERROR 1052 (23000): Column 'kode_bagian' in where clause is ambiguous", "bagian.kode_bagian, pegawai.kode_bagian")]
    [InlineData("ERROR 1247 (42S22): Reference 'total' not supported (reference to group function)", "Alias")]
    [InlineData("ERROR 1055 (42000): Expression #1 of SELECT list is not in GROUP BY clause", "GROUP BY")]
    [InlineData("ERROR 1046 (3D000): No database selected", "USE perusahaan;")]
    [InlineData("ERROR 1142 (42000): SELECT command denied to user 'a'@'b' for table 'c'", "izin")]
    public void CommonErrorsAreExplained(string line, string expected)
    {
        var session = Fixtures.Session("perusahaan");
        Assert.Contains(expected, ErrorAssistant.Explain(line, session, Fixtures.Vocabulary));
        session.Interpret("tampilkan semua pegawai");
        Assert.Contains("SELECT *\nFROM pegawai;", ErrorAssistant.Explain(line, session, Fixtures.Vocabulary));
    }

    [Fact]
    public void OrdinaryOutputIsNotAnError() =>
        Assert.Null(ErrorAssistant.Explain("| ERROR 1054 (42S22): x |", Fixtures.Session("perusahaan"), Fixtures.Vocabulary));

    // ---- robustness ----

    /// <summary>Random word order must end in a query or a diagnostic, never in an exception or an endless loop.</summary>
    [Fact]
    public void RandomRequestsNeverCrash()
    {
        var words = Fixtures.Cases().SelectMany(c => c.Text.Split(' ')).Concat(["(", ")", ",", "'", "''", "*", ".", "`", "\\", "💡", "5", "-1", "99999999999999999999999999999999"]).Distinct().ToArray();
        var random = new Random(20240601);
        var session = Fixtures.Session("perusahaan");
        int produced = 0;
        for (int i = 0; i < 20000; i++)
        {
            var text = string.Join(' ', Enumerable.Range(0, random.Next(1, 14)).Select(_ => words[random.Next(words.Length)]));
            var result = session.Interpret(text);
            if (result.Query is null)
            {
                Assert.False(string.IsNullOrEmpty(result.Message), text);
                continue;
            }
            produced++;
            var sql = SqlSerializer.ToSingleLine(result.Query);
            Assert.True(sql.StartsWith("SELECT ") && sql.EndsWith(';') && !sql.Any(char.IsControl), text);
            QueryValidator.Validate(result.Query, Perusahaan);
        }
        Assert.True(produced > 100, $"only {produced} queries");
    }
}
