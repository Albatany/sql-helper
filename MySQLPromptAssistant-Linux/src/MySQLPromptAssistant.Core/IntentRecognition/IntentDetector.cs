using MySQLPromptAssistant.Core.Grammar;
using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.IntentRecognition;

/// <summary><see cref="Continue"/> is a follow-up nobody announced: "rata-rata gajinya berapa" speaks of the rows found before.</summary>
internal enum Intent { NewQuery, FollowUp, Continue, Undo }

internal static class IntentDetector
{
    public static Intent Detect(IReadOnlyList<Lexeme> lexemes, SelectQuery? last)
    {
        bool hasPrevious = last is not null;
        var rest = lexemes.SkipWhile(l => l.Concept is Concept.Noise or Concept.And or Concept.Then || l.Symbol == ",").ToList();
        if (rest.Count == 0)
        {
            throw new RequestException(DiagnosticCode.Grammar, "Permintaan kosong. Contoh: tampilkan semua data pegawai",
                "The request is empty. For example: show all employees");
        }

        // What the opening verb acts on: "hapus pengurutan" edits the query, "hapus pegawai" would be a DELETE.
        var target = rest.Skip(1).FirstOrDefault(l => l.Concept is not (Concept.Noise or Concept.All or Concept.By or Concept.ColumnNoun));
        bool clauseNoun = target?.Concept is Concept.ConditionNoun or Concept.OrderNoun or Concept.OrderBy or Concept.LimitNoun or Concept.Limit
            or Concept.GroupNoun or Concept.Distinct;
        bool onTable = target is { Columns.Count: 0, Tables.Count: > 0 };
        bool entities = lexemes.Any(l => l.IsEntity || l.Values.Count > 0);
        // Naming a table starts anew, unless it is the one the last query was about.
        bool elsewhere = lexemes.Any(l => l is { Columns.Count: 0, Tables.Count: > 0, Verb: false } && l.Tables.All(t => t.Name != last?.From.Name));
        bool noTable = !lexemes.Any(l => l is { Columns.Count: 0, Tables.Count: > 0 });
        bool asks = rest[0].Concept is Concept.Show or Concept.Calculate || RequestParser.IsAggregateWord(rest[0].Concept);

        var intent = rest[0].Concept switch
        {
            Concept.Undo => Intent.Undo,
            Concept.Unsupported => throw RequestParser.Unsupported(rest[0].Text),
            _ when hasPrevious && !elsewhere && lexemes.Any(l => l.Concept == Concept.About) => Intent.FollowUp,
            Concept.Reverse => Intent.FollowUp,
            // "tanpa gaji" after a list leaves out that column.
            Concept.HasNo when hasPrevious && noTable && target is { Columns.Count: > 0 } && rest[0].Text.ToLowerInvariant() is "tanpa" or "without" => Intent.FollowUp,
            Concept.Remove when clauseNoun || target is { Columns.Count: > 0 } => Intent.FollowUp,
            Concept.Remove => throw NotSelect("Menghapus", "Deleting", "DELETE"),
            Concept.Replace when clauseNoun || target is { Number: not null } or { Quoted: not null } => Intent.FollowUp,
            Concept.Replace => throw NotSelect("Mengubah", "Changing", "UPDATE"),
            Concept.Add when onTable || target?.Concept == Concept.Data => throw NotSelect("Menambah", "Adding", "INSERT"),
            Concept.Add => Intent.FollowUp,
            // "tiap bagian ada berapa pegawai" asks something new; "per kota" alone regroups the last query.
            Concept.GroupBy when entities && rest.Any(l => RequestParser.IsAggregateWord(l.Concept)) => Intent.NewQuery,
            Concept.OrderBy or Concept.GroupBy or Concept.Limit or Concept.JoinInner when onTable && !(rest[0].Concept == Concept.GroupBy && rest.Count(l => l.IsEntity) == 1) => Intent.NewQuery,
            // "different cities of employees"
            Concept.Distinct when target is { IsEntity: true } => Intent.NewQuery,
            // "just the names of the employees"
            Concept.Limit when entities && !hasPrevious && target?.Number is null => Intent.NewQuery,
            Concept.Where when rest[0].Text.ToLowerInvariant() is "who" or "which" || entities && !hasPrevious => Intent.NewQuery,
            Concept.OrderBy or Concept.GroupBy or Concept.By or Concept.Limit or Concept.Where or Concept.With or Concept.ConditionNoun or Concept.Except
                or Concept.Or or Concept.Distinct or Concept.Desc or Concept.Asc or Concept.JoinInner or Concept.JoinLeft or Concept.JoinRight => Intent.FollowUp,
            Concept.Top or Concept.In or Concept.From when hasPrevious && noTable => Intent.FollowUp,
            // "dan gajinya", "also the city", "and their department"
            _ when hasPrevious && !asks && lexemes.Take(lexemes.Count - rest.Count).Any(l => l.Concept == Concept.And || l.Text.ToLowerInvariant() is "juga" or "also") => Intent.FollowUp,
            _ when hasPrevious && !entities && (rest[0].Concept == Concept.Show || rest[0].Number is not null) => Intent.FollowUp,
            _ when hasPrevious && noTable && (!entities && asks || PointsBack(lexemes, rest[0])) => Intent.Continue,
            // "earning at least 5 million", "hired after 2020", "tampilkan nama dan gaji saja": about the rows found before, if they have those columns
            _ when hasPrevious && noTable && lexemes.Where(l => l.Columns.Count > 0).All(l => l.Columns.Any(c => c.Table.Name == last!.From.Name))
                && (!asks && IsCondition(rest) || entities && lexemes.Any(l => l.Text.ToLowerInvariant() is "saja" or "hanya" or "cukup" or "only" or "just")) => Intent.Continue,
            _ => Intent.NewQuery,
        };
        if (intent == Intent.FollowUp && !hasPrevious)
        {
            throw new RequestException(DiagnosticCode.NoContext, "Belum ada query sebelumnya untuk diubah. Mulai dengan, misalnya: tampilkan semua data pegawai",
                "There is no earlier query to change. Start with, for example: show all employees");
        }
        return intent;
    }

    /// <summary>"gaji di atas 5 juta", "named 'Ana'", "hired after 2020"</summary>
    private static bool IsCondition(List<Lexeme> request)
    {
        var next = request.Skip(1).FirstOrDefault(l => l.Concept is not Concept.Noise);
        return next is not null && (request[0].Concept == Concept.Happened || request[0].Columns.Count > 0
            && (next.Symbol is "=" or "!=" or "<>" or ">" or ">=" or "<" or "<=" || next.Quoted is not null || next.Number is not null || next.IsName
                || next.Concept is Concept.Gt or Concept.Ge or Concept.Lt or Concept.Le or Concept.BoundMin or Concept.BoundMax or Concept.Eq or Concept.Ne or Concept.Not
                    or Concept.Between or Concept.In or Concept.Contains or Concept.StartsWith or Concept.EndsWith or Concept.IsNull or Concept.IsNotNull or Concept.Zero or Concept.Available));
    }

    /// <summary>"gajinya", "their names", "of them": the rows meant are the ones found before. In "siapa yang gajinya ..." they are not.</summary>
    private static bool PointsBack(IReadOnlyList<Lexeme> lexemes, Lexeme opening) =>
        lexemes.Any(l => l.Text.ToLowerInvariant() is "them" or "those" or "these" or "mereka" or "tersebut" or "tadi")
        || !(opening.Text.ToLowerInvariant() is "who" or "which" || opening.Text.StartsWith("siapa", StringComparison.OrdinalIgnoreCase))
        && lexemes.Any(l => l.Text.ToLowerInvariant() is "their" or "its"
            || l.Text.EndsWith("nya", StringComparison.OrdinalIgnoreCase) && (l.IsEntity || RequestParser.IsAggregateWord(l.Concept)) && !l.Text.Equals("banyaknya", StringComparison.OrdinalIgnoreCase));

    private static RequestException NotSelect(string id, string en, string statement) => new(DiagnosticCode.Unsupported,
        $"{id} data ({statement}) tidak didukung. Asisten ini hanya membuat query SELECT.", $"{en} data ({statement}) is not supported. This assistant only writes SELECT queries.");
}
