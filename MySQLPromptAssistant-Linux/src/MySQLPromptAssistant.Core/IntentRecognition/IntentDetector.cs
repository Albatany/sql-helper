using MySQLPromptAssistant.Core.Grammar;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.IntentRecognition;

internal enum Intent { NewQuery, FollowUp, Undo }

internal static class IntentDetector
{
    private const string OnlySelect = "Versi ini hanya membuat query SELECT.";

    public static Intent Detect(IReadOnlyList<Lexeme> lexemes, bool hasPrevious)
    {
        if (lexemes.FirstOrDefault(l => l.Concept == Concept.Unsupported) is { } word)
            throw new RequestException(DiagnosticCode.Unsupported, $"'{word.Text}' belum didukung. {OnlySelect}");

        var rest = lexemes.SkipWhile(l => l.Concept is Concept.Noise or Concept.And or Concept.Then || l.Symbol == ",").ToList();
        if (rest.Count == 0)
            throw new RequestException(DiagnosticCode.Grammar, "Permintaan kosong. Contoh: tampilkan semua data pegawai");

        // What the opening verb acts on: "hapus pengurutan" edits the query, "hapus pegawai" would be a DELETE.
        var target = rest.Skip(1).FirstOrDefault(l => l.Concept is not (Concept.Noise or Concept.All or Concept.By or Concept.ColumnNoun));
        bool clauseNoun = target?.Concept is Concept.ConditionNoun or Concept.OrderNoun or Concept.LimitNoun or Concept.Limit
            or Concept.GroupNoun or Concept.Distinct;
        bool intoTable = target is { Columns.Count: 0, Tables.Count: > 0 } || target?.Concept == Concept.Data;

        var intent = rest[0].Concept switch
        {
            Concept.Undo => Intent.Undo,
            Concept.Remove when clauseNoun || target is { Columns.Count: > 0 } => Intent.FollowUp,
            Concept.Remove => throw new RequestException(DiagnosticCode.Unsupported, $"Menghapus data (DELETE) tidak didukung. {OnlySelect}"),
            Concept.Replace when clauseNoun => Intent.FollowUp,
            Concept.Replace => throw new RequestException(DiagnosticCode.Unsupported, $"Mengubah data (UPDATE) tidak didukung. {OnlySelect}"),
            Concept.Add when intoTable => throw new RequestException(DiagnosticCode.Unsupported, $"Menambah data (INSERT) tidak didukung. {OnlySelect}"),
            Concept.Add => Intent.FollowUp,
            Concept.OrderBy or Concept.GroupBy or Concept.Limit or Concept.JoinInner when target is { Tables.Count: > 0 } && !NamesColumnOnly(rest) => Intent.NewQuery,
            Concept.OrderBy or Concept.GroupBy or Concept.By or Concept.Limit or Concept.Where or Concept.With or Concept.ConditionNoun
                or Concept.Or or Concept.Distinct or Concept.JoinInner or Concept.JoinLeft or Concept.JoinRight => Intent.FollowUp,
            Concept.Show when hasPrevious && !lexemes.Any(l => l.IsEntity) => Intent.FollowUp,
            _ => Intent.NewQuery,
        };
        if (intent != Intent.NewQuery && !hasPrevious)
            throw new RequestException(DiagnosticCode.NoContext, "Belum ada query sebelumnya untuk diubah. Mulai dengan, misalnya: tampilkan semua data pegawai");
        return intent;
    }

    /// <summary>"kelompokkan per bagian" names only a grouping; "urutkan pegawai berdasarkan gaji" names a table to query.</summary>
    private static bool NamesColumnOnly(List<Lexeme> rest) => rest.Count(l => l.IsEntity) == 1 && rest[0].Concept == Concept.GroupBy;
}
