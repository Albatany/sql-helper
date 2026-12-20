using MySQLPromptAssistant.Core.QueryContext;
using MySQLPromptAssistant.Core.SqlBuilder;
using MySQLPromptAssistant.Core.Tests;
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

    /// <summary>Every fixture query for this schema must be accepted by a real server with default settings.</summary>
    [Fact]
    public void GeneratedSqlIsAcceptedByTheServer()
    {
        var schema = SchemaLoader.Load(Settings(), DisposableMySql.Password, "perusahaan");
        int run = 0;
        foreach (var c in Fixtures.Cases().Where(c => c.Schema == "perusahaan" && c.Sql is not null))
        {
            var session = new AssistantSession(Fixtures.Vocabulary);
            session.UseSchema(schema);
            foreach (var text in c.After ?? [])
                session.Interpret(text);
            server.Execute("USE perusahaan; " + SqlSerializer.ToSingleLine(session.Interpret(c.Text).Query!));
            run++;
        }
        Assert.True(run > 80, $"{run}");
    }

    [Theory]
    [InlineData("tampilkan nama pegawai yang kotanya 'Jakarta' atau 'Bandung' dan gajinya di atas 5 juta urutkan berdasarkan nama", "Andi Wijaya\nBudi Santoso\n")]
    [InlineData("tampilkan jumlah pegawai per nama bagian termasuk bagian yang tidak punya pegawai urutkan berdasarkan nama bagian", "Keuangan\t1\nPemasaran\t2\nProduksi\t1\nRiset\t0\n")]
    [InlineData("tampilkan nama pegawai yang tidak punya kode bagian", "Rizky Pratama\n")]
    [InlineData("hitung data dari ringkasan", "5\n")] // a view, by name
    public void ResultsMeanWhatWasAsked(string request, string rows)
    {
        var session = new AssistantSession(Fixtures.Vocabulary);
        session.UseSchema(SchemaLoader.Load(Settings(), DisposableMySql.Password, "perusahaan"));
        Assert.Equal(rows, server.Execute("USE perusahaan; " + SqlSerializer.ToSingleLine(session.Interpret(request).Query!)));
    }

    [Theory]
    [InlineData("uji", "salah", "perusahaan", "Login metadata ditolak")]
    [InlineData("uji", DisposableMySql.Password, "tidak_ada", "tidak ada, atau akun")]
    [InlineData("uji", DisposableMySql.Password, "kosong", "Tidak ada tabel")]
    [InlineData("tamu", DisposableMySql.Password, "perusahaan", "tidak punya izin")]
    public void ProblemsAreExplainedWithoutThePassword(string user, string password, string database, string expected)
    {
        var error = Assert.Throws<MetadataException>(() => SchemaLoader.Load(Settings(user), password, database));
        Assert.Contains(expected, error.Message);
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
