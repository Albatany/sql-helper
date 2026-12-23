using MySQLPromptAssistant.Core.SqlAst;

namespace MySQLPromptAssistant.Core.SchemaModels;

/// <summary>Builds joins from declared foreign keys only. It never guesses a join condition from column names.</summary>
public static class RelationshipResolver
{
    public static List<JoinClause> Connect(DatabaseSchema schema, string from, IEnumerable<string> tables, Func<string, JoinType> typeOf)
    {
        var joined = new List<string> { from };
        var joins = new List<JoinClause>();
        foreach (var target in tables.Where(t => t != from).Distinct())
        {
            if (joined.Contains(target))
                continue;
            foreach (var (key, next) in Path(schema, joined, target))
            {
                joins.Add(new(typeOf(target), new(next), OnClause(key, next)));
                joined.Add(next);
            }
        }
        return joins;
    }

    /// <summary>The joined table's column goes on the right: pegawai.kode_bagian = bagian.kode_bagian.</summary>
    public static IReadOnlyList<(ColumnRef, ColumnRef)> OnClause(ForeignKey key, string joinedTable) =>
        [.. key.Columns.Select(c =>
        {
            var child = new ColumnRef(key.Table, c.Column);
            var parent = new ColumnRef(key.ReferencedTable, c.Referenced);
            return key.ReferencedTable == joinedTable ? (child, parent) : (parent, child);
        })];

    /// <summary>The shortest way from one of the tables to the target. It must be the only one of its length.</summary>
    public static List<(ForeignKey Key, string Next)> Path(DatabaseSchema schema, IReadOnlyList<string> from, string target)
    {
        var paths = from.Select(t => (Last: t, Steps: new List<(ForeignKey, string)>())).ToList();
        var seen = new HashSet<string>(from);
        while (paths.Count > 0)
        {
            paths = [.. paths.SelectMany(p => schema.ForeignKeys
                .Where(k => k.Table != k.ReferencedTable && (k.Table == p.Last || k.ReferencedTable == p.Last))
                .Select(k => (Key: k, Next: k.Table == p.Last ? k.ReferencedTable : k.Table))
                .Where(s => !seen.Contains(s.Next))
                .Select(s => (s.Next, p.Steps.Append((s.Key, s.Next)).ToList())))];
            var found = paths.Where(p => p.Last == target).ToList();
            if (found.Count == 1)
                return found[0].Steps;
            if (found.Count > 1)
            {
                throw Ambiguous(from[0], target, found.Select(p => p.Steps.Select(s => s.Item1)));
            }
            seen.UnionWith(paths.Select(p => p.Last));
        }
        throw new RequestException(DiagnosticCode.NoRelationship,
            $"Tidak ada foreign key yang menghubungkan tabel {from[0]} dan {target}, jadi syarat JOIN tidak bisa ditentukan.",
            $"No foreign key links the tables {from[0]} and {target}, so the JOIN condition is unknown.");
    }

    public static RequestException Ambiguous(string first, string second, IEnumerable<IEnumerable<ForeignKey>> paths)
    {
        var options = paths.Select(p => string.Join(" + ", p.SelectMany(k => k.Columns.Select(c => $"{k.Table}.{c.Column} = {k.ReferencedTable}.{c.Referenced}")))).ToList();
        return new(DiagnosticCode.AmbiguousRelationship,
            $"Ada lebih dari satu relasi antara {first} dan {second}: {string.Join(" atau ", options)}. JOIN ini harus ditulis manual.",
            $"There is more than one relationship between {first} and {second}: {string.Join(" or ", options)}. Write this JOIN by hand.");
    }
}
