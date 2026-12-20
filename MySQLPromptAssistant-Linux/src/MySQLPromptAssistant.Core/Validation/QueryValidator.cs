using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.SqlBuilder;

namespace MySQLPromptAssistant.Core.Validation;

/// <summary>Checks a finished query against the schema. It does not trust the parser: every query passes here before it is typed.</summary>
public static class QueryValidator
{
    public static void Validate(SelectQuery query, DatabaseSchema schema)
    {
        var tables = new HashSet<string> { query.From.Name };
        RequireTable(schema, query.From.Name);
        foreach (var join in query.Joins)
        {
            RequireTable(schema, join.Table.Name);
            bool declared = schema.ForeignKeys.Any(k => RelationshipResolver.OnClause(k, join.Table.Name).SequenceEqual(join.On));
            if (!declared || !join.On.All(p => tables.Contains(p.Left.Table)))
                throw new RequestException(DiagnosticCode.NoRelationship, $"JOIN ke {join.Table.Name} tidak sesuai dengan foreign key di skema.");
            if (!tables.Add(join.Table.Name))
                throw new RequestException(DiagnosticCode.Unsupported, $"Tabel {join.Table.Name} dipakai dua kali. Self-join belum didukung.");
        }

        var orderBy = query.OrderBy ?? [];
        var expressions = query.Items.Select(i => i.Expression).Concat(query.Where.Expressions()).Concat(query.GroupBy?.Columns ?? [])
            .Concat(query.Having?.Condition.Expressions() ?? []).Concat(orderBy.Select(o => o.Expression)).ToList();
        foreach (var expression in expressions)
            CheckExpression(expression, schema, tables);
        foreach (var condition in new[] { query.Where, query.Having?.Condition })
            CheckTypes(condition, schema);

        if (query.Items.Count == 0)
            throw new RequestException(DiagnosticCode.Grammar, "Query harus menampilkan paling sedikit satu kolom.");
        if (query.Where.HasAggregate())
            throw new RequestException(DiagnosticCode.InvalidGrouping, "Fungsi agregat tidak boleh dipakai di WHERE.");
        if (query.Limit is { Count: < 1 })
            throw new RequestException(DiagnosticCode.InvalidValue, "Batas jumlah baris harus lebih dari nol.");
        CheckGrouping(query, orderBy);
    }

    private static void RequireTable(DatabaseSchema schema, string name)
    {
        if (!schema.Tables.Any(t => t.Name == name))
            throw new RequestException(DiagnosticCode.UnknownTable, $"Tabel {name} tidak ada di database {schema.Name}.");
    }

    private static void CheckExpression(Expression expression, DatabaseSchema schema, HashSet<string> tables)
    {
        if (expression.Table() is { } table && !tables.Contains(table))
            throw new RequestException(DiagnosticCode.UnknownTable, $"Tabel {table} belum digabungkan ke query.");
        if (expression.Column() is not { } column)
            return;
        var info = schema.Find(column.Table)?.Find(column.Column)
            ?? throw new RequestException(DiagnosticCode.UnknownColumn, $"Kolom {column.Table}.{column.Column} tidak ada.");
        if (expression is AggregateExpression { Function: AggregateFunction.Sum or AggregateFunction.Avg } && info.Kind != ColumnKind.Numeric)
            throw new RequestException(DiagnosticCode.InvalidValue, $"SUM dan AVG hanya untuk kolom angka, bukan {column.Column}.");
    }

    private static void CheckTypes(Condition? condition, DatabaseSchema schema)
    {
        void Check(Expression operand, params IEnumerable<Literal> values)
        {
            bool numeric = operand is AggregateExpression { Function: not (AggregateFunction.Min or AggregateFunction.Max) }
                || schema.Find(operand.Column()!.Table)!.Find(operand.Column()!.Column)!.Kind == ColumnKind.Numeric;
            if (values.Any(v => v is NumberLiteral != numeric))
                throw new RequestException(DiagnosticCode.InvalidValue, $"Tipe nilai tidak cocok dengan {SqlSerializer.Serialize(operand, false)}.");
        }
        switch (condition)
        {
            case LogicalExpression l:
                foreach (var term in l.Terms)
                    CheckTypes(term, schema);
                break;
            case ComparisonExpression c:
                Check(c.Left, c.Right);
                break;
            case BetweenExpression c:
                Check(c.Operand, c.Low, c.High);
                break;
            case InExpression c:
                Check(c.Operand, c.Values);
                break;
        }
    }

    private static void CheckGrouping(SelectQuery query, IReadOnlyList<OrderByItem> orderBy)
    {
        var groups = query.GroupBy?.Columns ?? [];
        bool grouped = groups.Count > 0 || query.Having is not null || query.Items.Any(i => i.Expression is AggregateExpression);
        if (!grouped)
        {
            if (orderBy.Any(o => o.Expression is AggregateExpression))
                throw new RequestException(DiagnosticCode.InvalidGrouping, "Pengurutan dengan fungsi agregat butuh pengelompokan, misalnya 'per nama bagian'.");
            if (query.Distinct && !query.Items.Any(i => i.Expression is Star)
                && orderBy.FirstOrDefault(o => !query.Items.Any(i => i.Expression == o.Expression)) is { } hidden)
            {
                throw new RequestException(DiagnosticCode.InvalidGrouping,
                    $"Dengan DISTINCT, kolom pengurutan {SqlSerializer.Serialize(hidden.Expression, false)} harus ikut ditampilkan.");
            }
            return;
        }
        if (query.Items.Any(i => i.Expression is Star))
        {
            throw new RequestException(DiagnosticCode.InvalidGrouping,
                "Semua kolom (*) tidak bisa digabung dengan pengelompokan. Sebutkan yang dihitung, misalnya 'jumlah pegawai per bagian'.");
        }
        var loose = query.Items.Select(i => i.Expression).Concat(query.Having?.Condition.Expressions() ?? []).Concat(orderBy.Select(o => o.Expression))
            .OfType<ColumnRef>().FirstOrDefault(c => !groups.Contains(c));
        if (loose is not null)
        {
            throw new RequestException(DiagnosticCode.InvalidGrouping,
                $"Kolom {loose.Column} dipakai bersama fungsi agregat tanpa dikelompokkan. Tambahkan 'per {loose.Column.Replace('_', ' ')}'.");
        }
    }
}
