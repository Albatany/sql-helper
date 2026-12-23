using System.Security.Authentication;
using MySqlConnector;
using MySQLPromptAssistant.Core;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Database.Connection;

namespace MySQLPromptAssistant.Database.Metadata;

/// <summary>The wording is meant for the user; it never contains the password.</summary>
public sealed class MetadataException(string id, string en, Exception? inner = null) : Exception(en, inner)
{
    public Wording Wording { get; } = new(id, en);
}

/// <summary>Reads table structure from INFORMATION_SCHEMA. These four SELECTs are the only queries the assistant runs itself.</summary>
public static class SchemaLoader
{
    private const string SchemaQuery = "SELECT SCHEMA_NAME FROM INFORMATION_SCHEMA.SCHEMATA WHERE SCHEMA_NAME = @name";

    private const string TableQuery =
        "SELECT TABLE_NAME, TABLE_TYPE FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = @name ORDER BY TABLE_NAME";

    private const string ColumnQuery =
        "SELECT TABLE_NAME, COLUMN_NAME, DATA_TYPE, IS_NULLABLE, COLUMN_KEY, COLUMN_TYPE FROM INFORMATION_SCHEMA.COLUMNS "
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
                ?? throw new MetadataException($"Database '{database}' tidak ada, atau akun ini tidak punya izin untuk melihatnya.",
                    $"The database '{database}' does not exist, or this account may not see it.");
            var columns = Query(connection, ColumnQuery, name, r => (Table: r.GetString(0), Column: new ColumnInfo(
                r.GetString(1), DataType(r.GetString(2), r.GetString(5)), r.GetString(3) == "YES", r.GetString(4) == "PRI", r.GetString(4) == "UNI")))
                .ToLookup(c => c.Table, c => c.Column);
            var tables = Query(connection, TableQuery, name, r => new TableInfo(r.GetString(0), [.. columns[r.GetString(0)]], r.GetString(1) != "BASE TABLE"));
            var keys = Query(connection, ForeignKeyQuery, name, r => (Name: r.GetString(0), Table: r.GetString(1), Column: r.GetString(2), RefTable: r.GetString(3), RefColumn: r.GetString(4)))
                .GroupBy(k => (k.Table, k.Name))
                .Select(g => new ForeignKey(g.Key.Name, g.Key.Table, g.First().RefTable, [.. g.Select(k => (k.Column, k.RefColumn))]));

            if (tables.Count == 0)
            {
                throw new MetadataException($"Tidak ada tabel yang terlihat di database '{name}'. Database kosong, atau akun ini butuh izin SELECT pada tabelnya.",
                    $"No tables are visible in the database '{name}'. It is empty, or this account needs the SELECT privilege on its tables.");
            }
            return new(name, tables, [.. keys]);
        }
        catch (MySqlException e)
        {
            var address = settings.Socket ?? $"{settings.Host}:{settings.Port}";
            var (id, en) = e.ErrorCode switch
            {
                MySqlErrorCode.AccessDenied => ("Login metadata ditolak. Periksa nama pengguna dan kata sandi.", "The metadata login was refused. Check the user name and the password."),
                MySqlErrorCode.UnableToConnectToHost when e.InnerException is AuthenticationException => (
                    $"Sertifikat TLS server tidak bisa diverifikasi (mode {settings.TlsMode}). Periksa --tls-ca dan nama host.",
                    $"The server's TLS certificate cannot be verified (mode {settings.TlsMode}). Check --tls-ca and the host name."),
                MySqlErrorCode.UnableToConnectToHost => (
                    $"Tidak bisa terhubung ke {address}. Pastikan server MySQL berjalan. ({e.Message})",
                    $"Cannot connect to {address}. Make sure the MySQL server is running. ({e.Message})"),
                _ => ($"Metadata tidak bisa dibaca: {e.Message}", $"The metadata cannot be read: {e.Message}"),
            };
            throw new MetadataException(id, en, e);
        }
        catch (Exception e) when (e is not MetadataException)
        {
            throw new MetadataException($"Metadata tidak bisa dibaca: {e.Message}", $"The metadata cannot be read: {e.Message}", e);
        }
    }

    /// <summary>The full type matters only for ENUM, which lists its values, and for TINYINT(1), which is how MySQL stores BOOLEAN.</summary>
    private static string DataType(string name, string full) => name == "enum" || full == "tinyint(1)" ? full : name;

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
