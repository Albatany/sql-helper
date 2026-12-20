using System.Security.Authentication;
using MySqlConnector;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Database.Connection;

namespace MySQLPromptAssistant.Database.Metadata;

/// <summary>The message is meant for the user; it never contains the password.</summary>
public sealed class MetadataException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Reads table structure from INFORMATION_SCHEMA. These four SELECTs are the only queries the assistant runs itself.</summary>
public static class SchemaLoader
{
    private const string SchemaQuery = "SELECT SCHEMA_NAME FROM INFORMATION_SCHEMA.SCHEMATA WHERE SCHEMA_NAME = @name";

    private const string TableQuery =
        "SELECT TABLE_NAME, TABLE_TYPE FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = @name ORDER BY TABLE_NAME";

    private const string ColumnQuery =
        "SELECT TABLE_NAME, COLUMN_NAME, DATA_TYPE, IS_NULLABLE, COLUMN_KEY FROM INFORMATION_SCHEMA.COLUMNS "
        + "WHERE TABLE_SCHEMA = @name ORDER BY TABLE_NAME, ORDINAL_POSITION";

    private const string ForeignKeyQuery =
        "SELECT CONSTRAINT_NAME, TABLE_NAME, COLUMN_NAME, REFERENCED_TABLE_NAME, REFERENCED_COLUMN_NAME "
        + "FROM INFORMATION_SCHEMA.KEY_COLUMN_USAGE WHERE TABLE_SCHEMA = @name AND REFERENCED_TABLE_SCHEMA = @name "
        + "ORDER BY TABLE_NAME, CONSTRAINT_NAME, ORDINAL_POSITION";

    public static DatabaseSchema Load(ConnectionSettings settings, string password, string database)
    {
        try
        {
            using var connection = new MySqlConnection(settings.ConnectionString(password));
            connection.Open();

            var name = Query(connection, SchemaQuery, database, r => r.GetString(0)).FirstOrDefault()
                ?? throw new MetadataException($"Database '{database}' tidak ada, atau akun ini tidak punya izin untuk melihatnya.");
            var columns = Query(connection, ColumnQuery, name, r => (Table: r.GetString(0), Column: new ColumnInfo(
                r.GetString(1), r.GetString(2), r.GetString(3) == "YES", r.GetString(4) == "PRI", r.GetString(4) == "UNI")))
                .ToLookup(c => c.Table, c => c.Column);
            var tables = Query(connection, TableQuery, name, r => new TableInfo(r.GetString(0), [.. columns[r.GetString(0)]], r.GetString(1) != "BASE TABLE"));
            var keys = Query(connection, ForeignKeyQuery, name, r => (Name: r.GetString(0), Table: r.GetString(1), Column: r.GetString(2), RefTable: r.GetString(3), RefColumn: r.GetString(4)))
                .GroupBy(k => (k.Table, k.Name))
                .Select(g => new ForeignKey(g.Key.Name, g.Key.Table, g.First().RefTable, [.. g.Select(k => (k.Column, k.RefColumn))]));

            if (tables.Count == 0)
                throw new MetadataException($"Tidak ada tabel yang terlihat di database '{name}'. Database kosong, atau akun ini butuh izin SELECT pada tabelnya.");
            return new(name, tables, [.. keys]);
        }
        catch (MySqlException e)
        {
            throw new MetadataException(e.ErrorCode switch
            {
                MySqlErrorCode.AccessDenied => "Login metadata ditolak. Periksa nama pengguna dan kata sandi.",
                MySqlErrorCode.UnableToConnectToHost when e.InnerException is AuthenticationException =>
                    $"Sertifikat TLS server tidak bisa diverifikasi (mode {settings.TlsMode}). Periksa --tls-ca dan nama host.",
                MySqlErrorCode.UnableToConnectToHost =>
                    $"Tidak bisa terhubung ke {settings.Socket ?? $"{settings.Host}:{settings.Port}"}. Pastikan server MySQL berjalan. ({e.Message})",
                _ => $"Metadata tidak bisa dibaca: {e.Message}",
            }, e);
        }
        catch (Exception e) when (e is not MetadataException)
        {
            throw new MetadataException($"Metadata tidak bisa dibaca: {e.Message}", e);
        }
    }

    private static List<T> Query<T>(MySqlConnection connection, string sql, string name, Func<MySqlDataReader, T> read)
    {
        using var command = new MySqlCommand(sql, connection);
        command.Parameters.AddWithValue("@name", name);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            // A name with control characters could act as key presses or terminal commands, so such objects are left out.
            if (!Enumerable.Range(0, reader.FieldCount).Any(i => !reader.IsDBNull(i) && reader.GetString(i).Any(char.IsControl)))
                rows.Add(read(reader));
        }
        return rows;
    }
}
