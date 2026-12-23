using MySQLPromptAssistant.Core.Grammar;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.SqlBuilder;

namespace MySQLPromptAssistant.Core.Validation;

/// <summary>Checks a finished query against the schema. It does not trust the parser: every query passes here before it is typed.</summary>
public static class QueryValidator
{
    public static void Validate(SelectQuery query, DatabaseSchema schema)
    {
        var tables = Joined(query.From.Name, query.Joins, schema);

        var orderBy = query.OrderBy ?? [];
        var expressions = query.Items.Select(i => i.Expression).Concat(query.Where.Expressions()).Concat(query.GroupBy?.Columns ?? [])
            .Concat(query.Having?.Condition.Expressions() ?? []).Concat(orderBy.Select(o => o.Expression)).ToList();
        foreach (var expression in expressions)
            CheckExpression(expression, query, schema, tables);
        foreach (var condition in new[] { query.Where, query.Having?.Condition })
            CheckCondition(condition, schema, tables);

        if (query.Items.Count == 0)
            throw new RequestException(DiagnosticCode.Grammar, "Query harus menampilkan paling sedikit satu kolom.", "A query must show at least one column.");
        if (query.Where.HasAggregate())
            throw new RequestException(DiagnosticCode.InvalidGrouping, "Fungsi agregat tidak boleh dipakai di WHERE.", "Aggregate functions are not allowed in WHERE.");
        if (query.Limit is { Count: < 1 })
            throw new RequestException(DiagnosticCode.InvalidValue, "Batas jumlah baris harus lebih dari nol.", "The number of rows must be greater than zero.");
        CheckGrouping(query, orderBy);
    }

    /// <summary>The tables of a FROM clause. Every join must follow a declared foreign key from a table that is already there.</summary>
    private static HashSet<string> Joined(string from, IReadOnlyList<JoinClause> joins, DatabaseSchema schema)
    {
        var tables = new HashSet<string> { from };
        RequireTable(schema, from);
        foreach (var join in joins)
        {
            RequireTable(schema, join.Table.Name);
            bool declared = schema.ForeignKeys.Any(k => RelationshipResolver.OnClause(k, join.Table.Name).SequenceEqual(join.On));
            if (!declared || !join.On.All(p => tables.Contains(p.Left.Table)))
                throw NotDeclared(join.Table.Name);
            if (!tables.Add(join.Table.Name))
            {
                throw new RequestException(DiagnosticCode.Unsupported, $"Tabel {join.Table.Name} dipakai dua kali. Self-join belum didukung.",
                    $"The table {join.Table.Name} is used twice. Self-joins are not supported.");
            }
        }
        return tables;
    }

    private static void RequireTable(DatabaseSchema schema, string name)
    {
        if (!schema.Tables.Any(t => t.Name == name))
            throw new RequestException(DiagnosticCode.UnknownTable, $"Tabel {name} tidak ada di database {schema.Name}.", $"The table {name} does not exist in the database {schema.Name}.");
    }

    private static RequestException NotDeclared(string table) => new(DiagnosticCode.NoRelationship,
        $"Hubungan ke {table} tidak sesuai dengan foreign key di skema.", $"The link to {table} does not match a foreign key in the schema.");

    /// <summary>A subquery may only follow a declared foreign key to a table of this query.</summary>
    private static void RequireKey(ForeignKey key, DatabaseSchema schema, HashSet<string> tables)
    {
        if (!schema.ForeignKeys.Any(key.IsSameAs) || !tables.Contains(key.ReferencedTable))
            throw NotDeclared(key.Table);
    }

    private static void CheckExpression(Expression expression, SelectQuery query, DatabaseSchema schema, HashSet<string> tables)
    {
        switch (expression)
        {
            case RelatedAggregate related:
                RequireKey(related.Key, schema, tables);
                CheckColumn(related.Aggregate, schema);
                if (related.Aggregate.Table() != related.Key.Table)
                    throw NotDeclared(related.Key.Table);
                CheckSubquery(related.Key, related.Joins ?? [], related.Aggregate.Filter, schema);
                // A joined table with several rows for one that is counted would count it several times.
                if ((related.Joins ?? []).FirstOrDefault(j => !schema.ForeignKeys.Any(k => k.ReferencedTable == j.Table.Name && RelationshipResolver.OnClause(k, j.Table.Name).SequenceEqual(j.On))) is { } repeats)
                    throw NotDeclared(repeats.Table.Name);
                return;
            case AggregateExpression { Filter: not null } filtered:
                throw new RequestException(DiagnosticCode.InvalidGrouping, $"Syarat untuk baris {filtered.Table()} yang dihitung belum bisa dipakai bersama pengelompokan.",
                    $"A condition on the {filtered.Table()} that are counted cannot be combined with a grouping yet.");
            case AliasRef alias:
                if (!query.Items.Any(i => i.Alias == alias.Alias))
                    throw new RequestException(DiagnosticCode.UnknownColumn, $"Alias {alias.Alias} tidak ada di daftar kolom.", $"The alias {alias.Alias} is not among the columns shown.");
                return;
        }
        if (expression.Table() is { } table && !tables.Contains(table))
            throw new RequestException(DiagnosticCode.UnknownTable, $"Tabel {table} belum digabungkan ke query.", $"The table {table} is not joined to the query.");
        CheckColumn(expression, schema);
    }

    private static void CheckColumn(Expression expression, DatabaseSchema schema)
    {
        if (expression.Column() is not { } column)
            return;
        var info = schema.Find(column.Table)?.Find(column.Column)
            ?? throw new RequestException(DiagnosticCode.UnknownColumn, $"Kolom {column.Table}.{column.Column} tidak ada.", $"The column {column.Table}.{column.Column} does not exist.");
        if (expression is AggregateExpression { Function: AggregateFunction.Sum or AggregateFunction.Avg } && info.Kind != ColumnKind.Numeric)
            throw new RequestException(DiagnosticCode.InvalidValue, $"SUM dan AVG hanya untuk kolom angka, bukan {column.Column}.", $"SUM and AVG need a numeric column, not {column.Column}.");
        if (expression is DatePartExpression && info.Kind != ColumnKind.Temporal)
            throw new RequestException(DiagnosticCode.InvalidValue, $"{column.Column} bukan kolom tanggal.", $"{column.Column} is not a date column.");
    }

    private static ColumnKind KindOf(Expression expression, DatabaseSchema schema) => expression switch
    {
        ColumnRef c => schema.Find(c.Table)!.Find(c.Column)!.Kind,
        AggregateExpression { Function: AggregateFunction.Min or AggregateFunction.Max, Argument: ColumnRef c } => KindOf(c, schema),
        TableAggregate t => KindOf(t.Aggregate, schema),
        RelatedAggregate r => KindOf(r.Aggregate, schema),
        StringLiteral => ColumnKind.Text,
        _ => ColumnKind.Numeric,
    };

    private static void CheckCondition(Condition? condition, DatabaseSchema schema, HashSet<string> tables)
    {
        void Check(Expression operand, params IEnumerable<Expression> values)
        {
            foreach (var value in values)
            {
                if (value is TableAggregate aggregate)
                {
                    RequireTable(schema, aggregate.Aggregate.Table() ?? "");
                    CheckColumn(aggregate.Aggregate, schema);
                }
                bool numeric = KindOf(operand, schema) == ColumnKind.Numeric;
                bool fits = value is Literal ? value is NumberLiteral == numeric : KindOf(value, schema) == KindOf(operand, schema);
                if (!fits)
                {
                    var name = SqlSerializer.Serialize(operand, false);
                    throw new RequestException(DiagnosticCode.InvalidValue, $"Tipe nilai tidak cocok dengan {name}.", $"The type of the value does not fit {name}.");
                }
            }
        }
        switch (condition)
        {
            case LogicalExpression l:
                CheckContradiction(l);
                foreach (var term in l.Terms)
                    CheckCondition(term, schema, tables);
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
            case ExistsExpression e:
                RequireKey(e.Key, schema, tables);
                CheckSubquery(e.Key, e.Joins ?? [], e.Filter, schema);
                break;
        }
    }

    /// <summary>
    /// The condition inside a subquery may only use the tables of that subquery. The table it points to must not be one of them:
    /// its name would then mean the inner one, and every row would match.
    /// </summary>
    private static void CheckSubquery(ForeignKey key, IReadOnlyList<JoinClause> joins, Condition? filter, DatabaseSchema schema)
    {
        var inside = Joined(key.Table, joins, schema);
        if (inside.Contains(key.ReferencedTable))
            throw NotDeclared(key.ReferencedTable);
        foreach (var operand in filter.Expressions())
        {
            if (operand is not ColumnRef column || !inside.Contains(column.Table))
                throw NotDeclared(key.Table);
            CheckColumn(operand, schema);
        }
        CheckCondition(filter, schema, inside);
    }

    /// <summary>"kota = 'A' AND kota = 'B'" and "gaji > 5 AND gaji < 3" find nothing. Somebody who asks for that means something else.</summary>
    private static void CheckContradiction(LogicalExpression and)
    {
        if (and.Operator != LogicalOperator.And)
            return;
        var exists = and.Terms.OfType<ExistsExpression>().ToList();
        if (exists.FirstOrDefault(e => e is { Negated: true, Filter: null } && exists.Any(o => !o.Negated && o.Key.IsSameAs(e.Key))) is { } none)
        {
            throw new RequestException(DiagnosticCode.Ambiguous, $"Permintaan ini sekaligus mencari yang tidak punya {none.Key.Table} dan yang punya. Tulis salah satunya saja.",
                $"This asks for rows without {none.Key.Table} and also for rows with them. Write only one of the two.");
        }
        foreach (var same in and.Terms.OfType<ComparisonExpression>().Where(c => c.Right is Literal).GroupBy(c => c.Left))
        {
            // Dates are written yyyy-MM-dd, so their text sorts like the dates. Other texts are only compared for equality.
            var equal = same.Where(c => c.Operator == ComparisonOperator.Equal).ToList();
            var low = same.Where(c => c.Operator is ComparisonOperator.Greater or ComparisonOperator.GreaterOrEqual).Concat(equal);
            var high = same.Where(c => c.Operator is ComparisonOperator.Less or ComparisonOperator.LessOrEqual).Concat(equal).ToList();
            foreach (var a in low)
            {
                var clash = high.FirstOrDefault(b => Order(a.Right, b.Right) is var order && (order > 0
                    || order == 0 && (a.Operator == ComparisonOperator.Greater || b.Operator == ComparisonOperator.Less)));
                if (clash is null)
                    continue;
                var name = same.Key.Column()?.Column ?? SqlSerializer.Serialize(same.Key, false);
                var (one, other) = (SqlSerializer.Serialize(a, false), SqlSerializer.Serialize(clash, false));
                throw new RequestException(DiagnosticCode.Ambiguous,
                    $"Tidak ada baris yang bisa memenuhi {one} dan sekaligus {other}. Pakai 'atau' untuk salah satunya, atau 'ganti kondisi {name}' untuk menggantinya.",
                    $"No row can have {one} and also {other}. Use 'or' for either of them, or 'change the condition on {name}' to replace it.");
            }
        }

        static int Order(Expression a, Expression b) => (a, b) switch
        {
            (NumberLiteral x, NumberLiteral y) => x.Value.CompareTo(y.Value),
            (StringLiteral x, StringLiteral y) => string.CompareOrdinal(x.Value, y.Value),
            _ => 0,
        };
    }

    private static void CheckGrouping(SelectQuery query, IReadOnlyList<OrderByItem> orderBy)
    {
        var groups = query.GroupBy?.Columns ?? [];
        if (query.Having is not null && groups.Count == 0)
        {
            throw new RequestException(DiagnosticCode.InvalidGrouping, "Hasil hitungannya cuma satu, jadi tidak bisa diberi syarat. Tambahkan pengelompokan, misalnya 'per kota'.",
                "There is only one total, so it cannot have a condition. Add a grouping, for example 'per city'.");
        }
        bool grouped = groups.Count > 0 || query.Having is not null || query.Items.Any(i => i.Expression is AggregateExpression);
        if (!grouped)
        {
            if (orderBy.Any(o => o.Expression is AggregateExpression))
            {
                throw new RequestException(DiagnosticCode.InvalidGrouping, "Pengurutan dengan fungsi agregat butuh pengelompokan, misalnya 'per nama bagian'.",
                    "Sorting by an aggregate needs a grouping, for example 'per department name'.");
            }
            if (query.Distinct && orderBy.FirstOrDefault(o => o.Expression is not AliasRef
                && !query.Items.Any(i => i.Expression == o.Expression || i.Expression is Star star && (star.Table ?? o.Expression.Table()) == o.Expression.Table())) is { } hidden)
            {
                var name = SqlSerializer.Serialize(hidden.Expression, false);
                throw new RequestException(DiagnosticCode.InvalidGrouping, $"Dengan DISTINCT, kolom pengurutan {name} harus ikut ditampilkan.",
                    $"With DISTINCT, the column {name} that sorts the rows must be shown too.");
            }
            return;
        }
        // The count of the orders of one customer belongs to a row, not to a group, unless the customers are the groups.
        bool PerRow(Expression e) => e is Star
            || e is RelatedAggregate r && !r.Key.Columns.All(c => groups.Contains(new ColumnRef(r.Key.ReferencedTable, c.Referenced)));
        var plain = query.Items.Select(i => i.Expression).Where(e => !groups.Contains(e)).ToList();
        if (plain.Concat(query.Having?.Condition.Expressions() ?? []).Concat(orderBy.Select(o => o.Expression)).Any(PerRow) || plain.Count > 0 && plain.All(e => e is ColumnRef))
        {
            if (groups.Count == 0)
            {
                throw new RequestException(DiagnosticCode.InvalidGrouping,
                    "Satu hasil hitungan tidak bisa tampil bersama baris satu per satu. Tambahkan pengelompokan, misalnya 'jumlah pegawai per kota'.",
                    "One total cannot be shown together with separate rows. Add a grouping, for example 'number of employees per city'.");
            }
            var from = query.From.Name;
            var by = groups[0].Column()?.Column.Replace('_', ' ') ?? "...";
            // "pesanan per bulan": counted per month, but sorted by the date itself
            string Group(Language language) => groups[0] is DatePartExpression d ? Draft.PartName(d.Part, language) : by;
            throw new RequestException(DiagnosticCode.InvalidGrouping,
                $"Tiap kelompok hanya punya satu baris, jadi sebutkan yang dihitung, misalnya 'jumlah {from} per {Group(Language.Indonesian)}'. Untuk mengurutkan saja, tulis 'urutkan berdasarkan {by}'.",
                $"Each group has only one row, so say what to calculate, for example 'number of {from} per {Group(Language.English)}'. To only sort the rows, write 'sort by {by}'.");
        }
        var loose = query.Items.Select(i => i.Expression).Concat(query.Having?.Condition.Expressions() ?? []).Concat(orderBy.Select(o => o.Expression))
            .Where(e => e is ColumnRef or DatePartExpression).FirstOrDefault(c => !groups.Contains(c));
        if (loose?.Column() is { } column)
        {
            var name = column.Column.Replace('_', ' ');
            throw new RequestException(DiagnosticCode.InvalidGrouping, $"Kolom {column.Column} dipakai bersama fungsi agregat tanpa dikelompokkan. Tambahkan 'per {name}'.",
                $"The column {column.Column} is used with an aggregate function but not grouped. Add 'per {name}'.");
        }
    }
}
