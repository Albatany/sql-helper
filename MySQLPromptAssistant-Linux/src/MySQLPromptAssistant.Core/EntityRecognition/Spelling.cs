using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.EntityRecognition;

/// <summary>Corrects a typing error when exactly one known word is close enough. Every correction is shown to the user.</summary>
public sealed class Spelling(EntityMatcher entities, VocabularyData vocabulary)
{
    private readonly string[] _schemaWords = [.. entities.SchemaWords().Where(w => w.Length >= 4)];

    public string? Correct(string word)
    {
        var typed = word.ToLowerInvariant();
        if (typed.Length < 4 || !typed.All(char.IsLetter) || _schemaWords.Contains(typed) || vocabulary.Words.Contains(typed))
            return null;
        // Names from the schema come first: in this request they are the likelier meaning.
        return Closest(typed, _schemaWords) ?? Closest(typed, vocabulary.Words);
    }

    public bool IsName(string word) => _schemaWords.Contains(word);

    private static string? Closest(string typed, IEnumerable<string> candidates)
    {
        // People rarely mistype the first letter, and allowing it would match far too much.
        int limit = typed.Length >= 8 ? 2 : 1;
        var close = candidates.Where(c => c[0] == typed[0] && Math.Abs(c.Length - typed.Length) <= limit && !IsOtherWord(c, typed))
            .Select(c => (Word: c, Distance: Distance(c, typed))).Where(c => c.Distance <= limit).ToList();
        if (close.Count == 0)
            return null;
        int best = close.Min(c => c.Distance);
        var nearest = close.Where(c => c.Distance == best).Select(c => c.Word).ToList();
        return nearest.Count == 1 ? nearest[0] : null;
    }

    /// <summary>With another letter, four letters are more often another word ("solo", "sold") than a mistake. "Returned" is a form of "return".</summary>
    private static bool IsOtherWord(string known, string typed) =>
        typed.Length == 4 && known.Length == 4 && !known.Order().SequenceEqual(typed.Order()) || typed.Length - known.Length == 2 && typed.StartsWith(known);

    /// <summary>Edit distance in which swapping two neighbouring letters counts as one mistake.</summary>
    public static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++)
            d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++)
            d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
            {
                d[i, j] = Math.Min(Math.Min(d[i - 1, j], d[i, j - 1]) + 1, d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        }
        return d[a.Length, b.Length];
    }
}
