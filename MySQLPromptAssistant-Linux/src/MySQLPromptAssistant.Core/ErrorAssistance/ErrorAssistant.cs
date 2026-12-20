using System.Text.RegularExpressions;
using MySQLPromptAssistant.Core.EntityRecognition;
using MySQLPromptAssistant.Core.QueryContext;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlBuilder;
using MySQLPromptAssistant.Core.Validation;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.ErrorAssistance;

/// <summary>Explains error lines printed by the client, such as "ERROR 1054 (42S22): Unknown column 'gji' in 'field list'".</summary>
public static partial class ErrorAssistant
{
    [GeneratedRegex(@"^ERROR (?<code>\d+) \(\w{5}\)(?: at line \d+)?: (?<text>.*)$")]
    public static partial Regex ErrorLine();

    [GeneratedRegex("'([^']*)'")]
    private static partial Regex QuotedName();

    public static string? Explain(string line, AssistantSession session, VocabularyData vocabulary)
    {
        var m = ErrorLine().Match(line.Trim());
        if (!m.Success)
            return null;
        var name = QuotedName().Match(m.Groups["text"].Value).Groups[1].Value;
        var schema = session.Schema;
        string shortName = name[(name.LastIndexOf('.') + 1)..];

        string explanation = int.Parse(m.Groups["code"].Value) switch
        {
            1054 => $"Kolom '{name}' tidak ada di tabel yang dipakai, atau alias dipakai di WHERE. Alias hanya bisa dipakai di HAVING dan ORDER BY."
                + Suggest(schema, shortName, vocabulary) + WhereIs(schema, shortName),
            1146 or 1051 => $"Tabel '{name}' tidak ada." + Suggest(schema, shortName, vocabulary)
                + (schema is null ? "" : $" Tabel di {schema.Name}: {string.Join(", ", schema.Tables.Select(t => t.Name))}."),
            1049 => $"Database '{name}' tidak ada di server, atau akun ini tidak boleh melihatnya. Jalankan SHOW DATABASES; untuk melihat daftarnya.",
            1064 => "Ada kesalahan penulisan SQL. Periksa bagian tepat sebelum teks yang dikutip server: koma berlebih, tanda kutip yang belum ditutup, atau kata kunci yang salah eja.",
            1052 => $"Kolom '{name}' ada di lebih dari satu tabel. Tulis nama tabelnya." + WhereIs(schema, shortName),
            1247 => $"Alias atau rujukan '{name}' tidak bisa dipakai di tempat itu. Ulangi ekspresi aslinya.",
            1055 or 1140 => "Semua kolom yang ditampilkan harus ada di GROUP BY atau dibungkus fungsi seperti SUM, AVG, MAX.",
            1111 => "Fungsi agregat seperti COUNT atau AVG tidak boleh dipakai di WHERE. Pindahkan syaratnya ke HAVING.",
            1046 => "Belum ada database yang dipilih di klien. Jalankan USE " + (schema is null ? "nama_database" : SqlSerializer.Identifier(schema.Name)) + ";",
            1044 or 1045 or 1142 or 1143 or 1227 => "Akun ini tidak punya izin untuk perintah tersebut. Minta izin SELECT kepada administrator database.",
            _ => "Belum ada penjelasan khusus untuk galat ini.",
        };
        return explanation + LastQuery(session);
    }

    private static string Suggest(DatabaseSchema? schema, string name, VocabularyData vocabulary) =>
        schema is not null && new EntityMatcher(schema, vocabulary).Suggest(name) is { } close && close != name ? $" Mungkin maksudnya '{close}'." : "";

    private static string WhereIs(DatabaseSchema? schema, string column)
    {
        var tables = schema?.Tables.Where(t => t.Find(column) is not null).Select(t => $"{t.Name}.{column}").ToList() ?? [];
        return tables.Count == 0 ? "" : $" Kolom itu ada sebagai {string.Join(", ", tables)}.";
    }

    /// <summary>Offers the last generated query only if it still fits the loaded schema.</summary>
    private static string LastQuery(AssistantSession session)
    {
        if (session.Last is not { } query || session.Schema is null)
            return "";
        try
        {
            QueryValidator.Validate(query, session.Schema);
            return $"\nQuery terakhir dari asisten yang cocok dengan skema:\n{SqlSerializer.ToMultiline(query)}";
        }
        catch (RequestException e)
        {
            return $"\nQuery terakhir dari asisten tidak cocok lagi dengan skema: {e.Message}";
        }
    }
}
