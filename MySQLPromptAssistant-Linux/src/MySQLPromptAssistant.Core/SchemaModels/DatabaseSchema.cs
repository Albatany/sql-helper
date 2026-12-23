using System.Text.RegularExpressions;

namespace MySQLPromptAssistant.Core.SchemaModels;

public enum ColumnKind { Numeric, Text, Temporal }

/// <param name="DataType">"int", "varchar" and so on. Two types carry more: "tinyint(1)" and "enum('a','b')".</param>
public sealed partial record ColumnInfo(string Name, string DataType, bool Nullable = true, bool PrimaryKey = false, bool Unique = false)
{
    public ColumnKind Kind => BaseType switch
    {
        "tinyint" or "smallint" or "mediumint" or "int" or "integer" or "bigint" or "decimal" or "numeric"
            or "float" or "double" or "real" or "bit" or "year" => ColumnKind.Numeric,
        "date" or "datetime" or "timestamp" or "time" => ColumnKind.Temporal,
        _ => ColumnKind.Text,
    };

    public string BaseType => DataType.Split('(', ' ')[0].ToLowerInvariant();

    /// <summary>MySQL has no boolean type; TINYINT(1) is what BOOLEAN creates.</summary>
    public bool IsBoolean => DataType.Equals("tinyint(1)", StringComparison.OrdinalIgnoreCase);

    public bool IsInteger => BaseType.EndsWith("int") || BaseType is "integer" or "year" or "bit";

    /// <summary>The values an ENUM column accepts. They are part of the table definition, not of its rows.</summary>
    public IReadOnlyList<string> Values => BaseType == "enum" ? [.. EnumValue().Matches(DataType).Select(m => m.Groups[1].Value.Replace("''", "'"))] : [];

    [GeneratedRegex("'((?:[^']|'')*)'")]
    private static partial Regex EnumValue();
}

public sealed record TableInfo(string Name, IReadOnlyList<ColumnInfo> Columns, bool IsView = false)
{
    public ColumnInfo? Find(string column) =>
        Columns.FirstOrDefault(c => c.Name.Equals(column, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One foreign key; composite keys have several column pairs.</summary>
public sealed record ForeignKey(string Name, string Table, string ReferencedTable, IReadOnlyList<(string Column, string Referenced)> Columns)
{
    /// <summary>Record equality would compare the column lists by reference, which fails after the schema is read again.</summary>
    public bool IsSameAs(ForeignKey other) =>
        (Name, Table, ReferencedTable) == (other.Name, other.Table, other.ReferencedTable) && Columns.SequenceEqual(other.Columns);
}

public sealed record DatabaseSchema(string Name, IReadOnlyList<TableInfo> Tables, IReadOnlyList<ForeignKey> ForeignKeys)
{
    // Table names are case-sensitive on Linux servers, so an exact match comes first.
    public TableInfo? Find(string table) =>
        Tables.FirstOrDefault(t => t.Name == table)
        ?? Tables.FirstOrDefault(t => t.Name.Equals(table, StringComparison.OrdinalIgnoreCase));

    public bool IsKey(string table, ColumnInfo column) =>
        column.PrimaryKey || ForeignKeys.Any(f => f.Table == table && f.Columns.Any(c => c.Column == column.Name));

    /// <summary>Foreign keys with which each row of <paramref name="child"/> points to one row of <paramref name="parent"/>.</summary>
    public List<ForeignKey> Keys(string child, string parent) =>
        [.. ForeignKeys.Where(k => k.Table == child && k.ReferencedTable == parent && child != parent)];
}
