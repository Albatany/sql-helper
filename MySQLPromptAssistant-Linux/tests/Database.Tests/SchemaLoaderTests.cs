using System.Text.RegularExpressions;
using MySqlConnector;
using MySQLPromptAssistant.Core.QueryContext;
using MySQLPromptAssistant.Core.SqlBuilder;
using MySQLPromptAssistant.Core.Tests;
using MySQLPromptAssistant.Core.Validation;
using MySQLPromptAssistant.Database.Connection;
using MySQLPromptAssistant.Database.Metadata;
using MySQLPromptAssistant.Tests.Shared;

namespace MySQLPromptAssistant.Database.Tests;

public class SchemaLoaderTests(DisposableMySql server) : IClassFixture<DisposableMySql>
{
    private ConnectionSettings Settings(string user = "uji")
    {
        Assert.SkipWhen(server.SkipReason is not null, server.SkipReason ?? "");
        return new(User: user, Socket: server.Socket);
    }

    [Fact]
    public void ReadsTablesColumnsKeysAndViews()
    {
        var schema = SchemaLoader.Load(Settings(), DisposableMySql.Password, "perusahaan");
        var expected = Fixtures.Schema("perusahaan");

        Assert.Equal("perusahaan", schema.Name);
        Assert.Equal(["bagian", "pegawai", "ringkasan"], schema.Tables.Select(t => t.Name));
        Assert.True(schema.Find("ringkasan")!.IsView);
        foreach (var table in expected.Tables)
            Assert.Equal(table.Columns, schema.Find(table.Name)!.Columns);
        var key = Assert.Single(schema.ForeignKeys);
        Assert.Equal(("fk_pegawai_bagian", "pegawai", "bagian"), (key.Name, key.Table, key.ReferencedTable));
        Assert.Equal([("kode_bagian", "kode_bagian")], key.Columns);
    }

    [Fact]
    public void EnumValuesAndBooleansAreRead()
    {
        Assert.SkipWhen(server.SkipReason is not null, server.SkipReason ?? "");
        server.Execute(Ddl("toko") + "GRANT ALL ON toko.* TO 'uji'@'localhost';");
        var schema = SchemaLoader.Load(Settings(), DisposableMySql.Password, "toko");
        Assert.Equal(["baru", "dibayar", "dikirim", "batal"], schema.Find("pesanan")!.Find("status")!.Values);
        Assert.True(schema.Find("produk")!.Find("aktif")!.IsBoolean);
        Assert.False(schema.Find("produk")!.Find("stok")!.IsBoolean);
    }

    /// <summary>
    /// A real server with default settings must accept the SQL of every fixture, and of thousands of requests made of
    /// random words. The parser and the validator are written by the same hand; the server is the independent check.
    /// </summary>
    [Theory]
    [InlineData("perusahaan")]
    [InlineData("toko")]
    [InlineData("company")]
    [InlineData("shop")]
    [InlineData("sekolah")]
    [InlineData("market")]
    public void GeneratedSqlIsAcceptedByTheServer(string schema)
    {
        Assert.SkipWhen(server.SkipReason is not null, server.SkipReason ?? "");
        var cases = Fixtures.Cases().Where(c => c.Schema == schema).ToList();
        var statements = cases.Select(c => c.Sql).OfType<string>().Select(s => s.Replace('\n', ' ')).ToHashSet();

        // Pieces of real requests, put together at random, follow-ups included.
        var pieces = cases.SelectMany(c => c.Text.Split(' ').Chunk(2)).Select(p => string.Join(' ', p)).Distinct().ToArray();
        var random = new Random(20261223);
        var session = Fixtures.Session(schema);
        for (int i = 0; i < 6000; i++)
        {
            var request = string.Join(' ', Enumerable.Range(0, random.Next(1, 6)).Select(_ => pieces[random.Next(pieces.Length)]));
            if (session.Interpret(request).Query is { } query)
                statements.Add(SqlSerializer.ToSingleLine(query));
        }
        Assert.True(statements.Count > 100, $"{statements.Count}");
        Explain(Ddl(schema, "semua_" + schema), statements);
    }

    /// <summary>What the checker lets through from an AI model must be SQL that the server understands the same way.</summary>
    [Fact]
    public void CheckedSqlIsAcceptedByTheServer()
    {
        Assert.SkipWhen(server.SkipReason is not null, server.SkipReason ?? "");
        Explain(Ddl("shop"), Fixtures.GuardCases().Select(c => c.Typed).OfType<string>());
    }

    /// <summary>A name on the list that the server does not know could be a function somebody defined, which may do anything.</summary>
    [Fact]
    public void AllowedFunctionsAreBuiltIn()
    {
        Assert.SkipWhen(server.SkipReason is not null, server.SkipReason ?? "");
        using var connection = new MySqlConnection($"Server={server.Socket};Protocol=Unix;User ID=root;Database=perusahaan");
        connection.Open();
        bool IsUnknown(string function)
        {
            using var command = new MySqlCommand($"SELECT {function}()", connection);
            return Record.Exception(command.ExecuteScalar) is MySqlException { Number: 1305 or 1630 };
        }
        Assert.True(IsUnknown("BUKAN_BAWAAN"));
        Assert.Equal([], SqlGuard.Functions.Where(IsUnknown).ToList());
    }

    private void Explain(string setup, IEnumerable<string> statements)
    {
        var script = setup + string.Join('\n', statements.Select(s => "EXPLAIN " + s));
        try
        {
            server.Execute(script);
        }
        catch (InvalidOperationException e)
        {
            var line = int.Parse(Regex.Match(e.Message, @"at line (\d+)").Groups[1].Value);
            Assert.Fail($"{e.Message}\n{script.Split('\n')[line - 1]}");
        }
    }

    /// <summary>The schema of a fixture as CREATE statements.</summary>
    private static string Ddl(string fixture, string? name = null)
    {
        var schema = Fixtures.Schema(fixture);
        string Type(string type) => type switch { "varchar" => "VARCHAR(100)", "decimal" => "DECIMAL(12,2)", _ => type };
        var id = SqlSerializer.Identifier;
        var sql = $"CREATE DATABASE {id(name ?? schema.Name)}; USE {id(name ?? schema.Name)};\n";
        foreach (var t in schema.Tables)
        {
            var columns = t.Columns.Select(c => $"{id(c.Name)} {Type(c.DataType)} {(c.Nullable ? "NULL" : "NOT NULL")}{(c.Unique ? " UNIQUE" : "")}");
            var key = string.Join(", ", t.Columns.Where(c => c.PrimaryKey).Select(c => id(c.Name)));
            sql += $"CREATE TABLE {id(t.Name)} ({string.Join(", ", columns)}{(key == "" ? "" : $", PRIMARY KEY ({key})")});\n";
        }
        foreach (var k in schema.ForeignKeys)
            sql += $"ALTER TABLE {id(k.Table)} ADD CONSTRAINT {id(k.Name)} FOREIGN KEY ({id(k.Columns[0].Column)}) REFERENCES {id(k.ReferencedTable)} ({id(k.Columns[0].Referenced)});\n";
        return sql;
    }

    [Theory]
    [InlineData("tampilkan nama pegawai yang kotanya 'Jakarta' atau 'Bandung' dan gajinya di atas 5 juta urutkan berdasarkan nama", "Andi Wijaya\nBudi Santoso\n")]
    [InlineData("tampilkan jumlah pegawai per nama bagian termasuk bagian yang tidak punya pegawai urutkan berdasarkan nama bagian", "Keuangan\t1\nPemasaran\t2\nProduksi\t1\nRiset\t0\n")]
    [InlineData("tampilkan nama pegawai yang tidak punya kode bagian", "Rizky Pratama\n")]
    [InlineData("hitung data dari ringkasan", "5\n")] // a view, by name
    [InlineData("nama bagian yang tidak punya pegawai", "Riset\n")]
    [InlineData("nama pegawai yang gajinya di atas rata-rata urut nama", "Andi Wijaya\nBudi Santoso\n")]
    [InlineData("nama pegawai yang masuk tahun 2020", "Siti Aminah\n")]
    [InlineData("nama bagian yang pegawainya bergaji di atas 5 juta urut nama", "Keuangan\nPemasaran\n")]
    [InlineData("nama bagian yang tidak punya pegawai di kota 'Jakarta' urut nama", "Produksi\nRiset\n")]
    public void ResultsMeanWhatWasAsked(string request, string rows)
    {
        var session = new AssistantSession(Fixtures.Vocabulary);
        session.UseSchema(SchemaLoader.Load(Settings(), DisposableMySql.Password, "perusahaan"));
        Assert.Equal(rows, server.Execute("USE perusahaan; " + SqlSerializer.ToSingleLine(session.Interpret(request).Query!)));
    }

    /// <summary>Joins that find the wrong row, or the right one twice, are valid SQL. Only data shows them.</summary>
    [Theory]
    [InlineData("nama siswa dengan nilai di bawah 60 di mapel 'Fisika' urut nama", "Ani\nCici\n")] // Budi is below 60 in Kimia, Cici twice in Fisika
    [InlineData("jumlah siswa dengan nilai di bawah 60 di mapel 'Fisika'", "2\n")]
    [InlineData("nama siswa yang tidak punya nilai di mapel 'Kimia' urut nama", "Cici\nDodi\n")]
    [InlineData("nama siswa dengan lebih dari 1 nilai di mapel 'Fisika'", "Cici\n")]
    [InlineData("nama siswa dan nama mapel yang nilainya di atas 80 urut nama siswa", "Ani\tKimia\nBudi\tFisika\n")]
    [InlineData("nama siswa dengan rata-rata nilai terendah", "Cici\t52.5000\n")] // Dodi has no nilai, and NULL sorts first
    [InlineData("nama siswa perempuan urut nama", "Ani\nCici\n")]
    public void ConditionsMeetTheSameRow(string request, string rows)
    {
        Assert.SkipWhen(server.SkipReason is not null, server.SkipReason ?? "");
        server.Execute("DROP DATABASE IF EXISTS sekolah; " + Ddl("sekolah") + """
            INSERT INTO siswa (id_siswa, nama_siswa, jenis_kelamin) VALUES (1, 'Ani', 'P'), (2, 'Budi', 'L'), (3, 'Cici', 'P'), (4, 'Dodi', 'L');
            INSERT INTO mapel VALUES (1, 'Fisika'), (2, 'Kimia');
            INSERT INTO nilai (id_nilai, id_siswa, id_mapel, skor) VALUES (1, 1, 1, 50), (2, 1, 2, 90), (3, 2, 1, 85), (4, 2, 2, 55), (5, 3, 1, 50), (6, 3, 1, 55);
            """);
        var query = Fixtures.Session("sekolah").Interpret(request);
        Assert.True(query.Query is not null, $"{query.Message}");
        Assert.Equal(rows, server.Execute("USE sekolah; " + SqlSerializer.ToSingleLine(query.Query!)));
    }

    [Theory]
    [InlineData("uji", "salah", "perusahaan", "Login metadata ditolak")]
    [InlineData("uji", DisposableMySql.Password, "tidak_ada", "tidak ada, atau akun")]
    [InlineData("uji", DisposableMySql.Password, "kosong", "Tidak ada tabel")]
    [InlineData("tamu", DisposableMySql.Password, "perusahaan", "tidak punya izin")]
    public void ProblemsAreExplainedWithoutThePassword(string user, string password, string database, string expected)
    {
        var error = Assert.Throws<MetadataException>(() => SchemaLoader.Load(Settings(user), password, database));
        Assert.Contains(expected, error.Wording.Id);
        Assert.NotEmpty(error.Wording.En);
        Assert.DoesNotContain(password, error.ToString());
    }

    [Fact]
    public void UnreachableServerIsExplained()
    {
        var error = Assert.Throws<MetadataException>(() => SchemaLoader.Load(new(Port: 1, User: "x"), "rahasia", "y"));
        Assert.Contains("127.0.0.1:1", error.Message);
        Assert.DoesNotContain("rahasia", error.ToString());
    }
}
