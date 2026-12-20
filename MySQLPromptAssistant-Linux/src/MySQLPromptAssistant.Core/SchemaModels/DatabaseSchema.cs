namespace MySQLPromptAssistant.Core.SchemaModels;

public enum ColumnKind { Numeric, Text, Temporal }

public sealed record ColumnInfo(string Name, string DataType, bool Nullable = true, bool PrimaryKey = false, bool Unique = false)
{
    public ColumnKind Kind => DataType.ToLowerInvariant().Split('(', ' ')[0] switch
    {
        "tinyint" or "smallint" or "mediumint" or "int" or "integer" or "bigint" or "decimal" or "numeric"
            or "float" or "double" or "real" or "bit" or "year" => ColumnKind.Numeric,
        "date" or "datetime" or "timestamp" or "time" => ColumnKind.Temporal,
        _ => ColumnKind.Text,
    };
}

public sealed record TableInfo(string Name, IReadOnlyList<ColumnInfo> Columns, bool IsView = false)
{
    public ColumnInfo? Find(string column) =>
        Columns.FirstOrDefault(c => c.Name.Equals(column, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One foreign key; composite keys have several column pairs.</summary>
public sealed record ForeignKey(string Name, string Table, string ReferencedTable, IReadOnlyList<(string Column, string Referenced)> Columns);

public sealed record DatabaseSchema(string Name, IReadOnlyList<TableInfo> Tables, IReadOnlyList<ForeignKey> ForeignKeys)
{
    // Table names are case-sensitive on Linux servers, so an exact match comes first.
    public TableInfo? Find(string table) =>
        Tables.FirstOrDefault(t => t.Name == table)
        ?? Tables.FirstOrDefault(t => t.Name.Equals(table, StringComparison.OrdinalIgnoreCase));

    public bool IsKey(string table, ColumnInfo column) =>
        column.PrimaryKey || ForeignKeys.Any(f => f.Table == table && f.Columns.Any(c => c.Column == column.Name));
}
