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
        if (!m.Success || !int.TryParse(m.Groups["code"].Value, out int code))
            return null;
        string T(string id, string en) => new Wording(id, en).In(session.Language);
        var name = QuotedName().Match(m.Groups["text"].Value).Groups[1].Value;
        var schema = session.Schema;
        string shortName = name[(name.LastIndexOf('.') + 1)..];

        string Suggest() => schema is not null && new EntityMatcher(schema, vocabulary).Suggest(shortName) is { } close && close != shortName
            ? T($" Mungkin maksudnya '{close}'.", $" Perhaps you mean '{close}'.") : "";
        string WhereIs()
        {
            var places = string.Join(", ", schema?.Tables.Where(t => t.Find(shortName) is not null).Select(t => $"{t.Name}.{shortName}") ?? []);
            return places == "" ? "" : T($" Kolom itu ada sebagai {places}.", $" That column exists as {places}.");
        }
        string Tables()
        {
            var names = string.Join(", ", schema?.Tables.Select(t => t.Name) ?? []);
            return schema is null ? "" : T($" Tabel di {schema.Name}: {names}.", $" The tables in {schema.Name} are: {names}.");
        }

        string explanation = code switch
        {
            1054 => T($"Kolom '{name}' tidak ada di tabel yang dipakai, atau alias dipakai di WHERE. Alias hanya bisa dipakai di HAVING dan ORDER BY.",
                $"The column '{name}' is not in the tables used, or an alias is used in WHERE. Aliases only work in HAVING and ORDER BY.") + Suggest() + WhereIs(),
            1146 or 1051 => T($"Tabel '{name}' tidak ada.", $"The table '{name}' does not exist.") + Suggest() + Tables(),
            1049 => T($"Database '{name}' tidak ada di server, atau akun ini tidak boleh melihatnya. Jalankan SHOW DATABASES; untuk melihat daftarnya.",
                $"The database '{name}' does not exist, or this account may not see it. Run SHOW DATABASES; for the list."),
            1064 => T("Ada kesalahan penulisan SQL. Periksa bagian tepat sebelum teks yang dikutip server: koma berlebih, tanda kutip yang belum ditutup, atau kata kunci yang salah eja.",
                "The SQL has a syntax error. Look just before the text the server quotes: an extra comma, an open quote, or a misspelled keyword."),
            1052 => T($"Kolom '{name}' ada di lebih dari satu tabel. Tulis nama tabelnya.", $"The column '{name}' is in more than one table. Write the table name with it.") + WhereIs(),
            1247 => T($"Alias atau rujukan '{name}' tidak bisa dipakai di tempat itu. Ulangi ekspresi aslinya.", $"The alias or reference '{name}' cannot be used there. Repeat the original expression."),
            1055 or 1140 => T("Semua kolom yang ditampilkan harus ada di GROUP BY atau dibungkus fungsi seperti SUM, AVG, MAX.",
                "Every column shown must be in GROUP BY or inside a function such as SUM, AVG or MAX."),
            1111 => T("Fungsi agregat seperti COUNT atau AVG tidak boleh dipakai di WHERE. Pindahkan syaratnya ke HAVING.",
                "Aggregate functions such as COUNT or AVG are not allowed in WHERE. Move the condition to HAVING."),
            1046 => T("Belum ada database yang dipilih di klien. Jalankan USE ", "No database is selected in the client. Run USE ")
                + (schema is null ? T("nama_database", "database_name") : SqlSerializer.Identifier(schema.Name)) + ";",
            1044 or 1045 or 1142 or 1143 or 1227 => T("Akun ini tidak punya izin untuk perintah tersebut. Minta izin SELECT kepada administrator database.",
                "This account has no permission for that. Ask the database administrator for the SELECT privilege."),
            _ => T("Belum ada penjelasan khusus untuk galat ini.", "There is no specific explanation for this error."),
        };
        return explanation + LastQuery();

        // Offers the last generated query only if it still fits the loaded schema.
        string LastQuery()
        {
            if (session.History.LastOrDefault() is not { } entry || schema is null)
                return "";
            try
            {
                return T("\nQuery terakhir dari asisten yang cocok dengan skema:\n", "\nThe assistant's last query that fits the schema:\n")
                    + SqlGuard.Check(entry.Sql.SingleLine, schema).Multiline;
            }
            catch (RequestException e)
            {
                return T("\nQuery terakhir dari asisten tidak cocok lagi dengan skema: ", "\nThe assistant's last query no longer fits the schema: ") + e.Wording.In(session.Language);
            }
        }
    }
}
