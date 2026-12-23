using MySQLPromptAssistant.Core.QueryContext;
using MySQLPromptAssistant.Core.SqlBuilder;

namespace MySQLPromptAssistant.Core.Tests;

public class LanguageTests
{
    public static TheoryData<int, string> Cases()
    {
        var data = new TheoryData<int, string>();
        foreach (var (c, i) in Fixtures.Cases().Select((c, i) => (c, i)))
            data.Add(i, $"{c.Group}: {c.Text}");
        return data;
    }

    [Theory, MemberData(nameof(Cases))]
    public void Fixture(int index, string name)
    {
        Assert.NotEmpty(name);
        var c = Fixtures.Cases()[index];
        var session = Fixtures.Session(c.Schema);
        foreach (var previous in c.After ?? [])
            Assert.Null(session.Interpret(previous).Message);

        var result = session.Interpret(c.Text);

        if (c.Error is not null)
        {
            Assert.Equal((c.Error, null), (result.Code?.ToString(), result.Query));
            Assert.All([result.Message!.Value.Id, result.Message.Value.En], text => Assert.False(string.IsNullOrWhiteSpace(text)));
            return;
        }
        Assert.True(result.Query is not null, $"{result.Code}: {result.Message}");
        Assert.Equal(c.Sql, SqlSerializer.ToMultiline(result.Query!));
        Assert.Equal(c.Sql!.Replace('\n', ' '), SqlSerializer.ToSingleLine(result.Query!));
        Assert.Equal(c.Ast, AstText.Of(result.Query!));
        Assert.Equal(c.Interpreted ? Confidence.Interpreted : Confidence.Exact, result.Confidence);
    }

    [Fact]
    public void FixtureCountMeetsTheSpecification()
    {
        var cases = Fixtures.Cases();
        Assert.True(cases.Count(c => c.Schema is "perusahaan" or "toko" or "sekolah") >= 450);
        Assert.True(cases.Count(c => c.Schema is "company" or "shop" or "market") >= 350);
    }

    /// <summary>The same question in both languages, on schemas in both languages, gives the same query.</summary>
    [Theory]
    [InlineData("perusahaan", "pegawai yang gajinya di atas 5 juta", "pegawai whose gaji is above 5 million")]
    [InlineData("perusahaan", "5 pegawai dengan gaji tertinggi", "top 5 pegawai by gaji")]
    [InlineData("company", "employees yang salary-nya di atas 5000", "employees with a salary above 5000")]
    [InlineData("company", "jumlah employees per city", "number of employees per city")]
    [InlineData("company", "karyawan yang gajinya di atas 5000", "employees who earn more than 5000")]
    [InlineData("shop", "produk yang stoknya habis", "products that are out of stock")]
    [InlineData("shop", "orders yang di-cancel bulan ini", "orders cancelled this month")]
    [InlineData("toko", "pelanggan yang belum pernah memesan", "customers who never ordered")]
    public void BothLanguagesMeanTheSame(string schema, string indonesian, string english)
    {
        var id = Fixtures.Session(schema).Interpret(indonesian);
        var en = Fixtures.Session(schema).Interpret(english);
        Assert.True(id.Query is not null && en.Query is not null, $"{id.Message}\n{en.Message}");
        Assert.Equal(SqlSerializer.ToSingleLine(id.Query!), SqlSerializer.ToSingleLine(en.Query!));
    }

    [Theory]
    [InlineData("employees earning above average", Language.English)]
    [InlineData("employees from Jakarta", Language.English)]
    [InlineData("karyawan yang gajinya di atas rata-rata", Language.Indonesian)]
    [InlineData("karyawan di Jakarta", Language.Indonesian)]
    public void TheAnswerIsInTheLanguageOfTheRequest(string request, Language expected)
    {
        var session = Fixtures.Session("company");
        session.Language = expected == Language.English ? Language.Indonesian : Language.English;
        session.Interpret(request);
        Assert.Equal(expected, session.Language);
    }
}
