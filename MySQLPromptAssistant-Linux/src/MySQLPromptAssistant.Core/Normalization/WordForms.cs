namespace MySQLPromptAssistant.Core.Normalization;

/// <summary>Strips Indonesian and English endings and prefixes, so that a word can be compared with a name in the schema.</summary>
public static class WordForms
{
    /// <summary>The word itself, and the word without "-nya", "'s" or its repetition: "gajinya", "employee's", "pegawai-pegawai".</summary>
    public static IEnumerable<string> Light(string word)
    {
        yield return word;
        if (word.EndsWith("'s") || word.EndsWith('\''))
            yield return word[..word.LastIndexOf('\'')];
        if (word.Length > 4 && word.EndsWith("nya") && word is not ("hanya" or "punya"))
            yield return word[..^3].TrimEnd('-'); // "gajinya", "salary-nya"
        int half = word.Length / 2;
        if (word.Length > 4 && word[half] == '-' && word[..half] == word[(half + 1)..])
            yield return word[..half];
    }

    /// <summary>
    /// Possible roots: "bergaji" → gaji, "memesan" → pesan, "hired" → hire. Several guesses per word are fine,
    /// because a guess only counts when it equals a root of a name in the schema.
    /// </summary>
    /// <param name="nouns">Also undo noun forms such as "pesanan" and "pembayaran".</param>
    public static HashSet<string> Roots(string word, bool nouns)
    {
        var roots = new HashSet<string>();
        foreach (var form in Light(word))
        {
            foreach (var stem in Endings(form, nouns))
            {
                foreach (var root in Prefixes(stem, nouns))
                {
                    if (root.Length >= 4 || root == word)
                        roots.Add(root);
                }
            }
        }
        return roots;
    }

    private static IEnumerable<string> Endings(string word, bool nouns)
    {
        yield return word;
        foreach (var ending in nouns ? new[] { "kan", "an" } : ["kan"])
        {
            if (word.EndsWith(ending))
                yield return word[..^ending.Length];
        }
        foreach (var ending in new[] { "ed", "ing" })
        {
            if (!word.EndsWith(ending) || word.Length < ending.Length + 3)
                continue;
            var stem = word[..^ending.Length];
            yield return stem;                       // ordered
            yield return stem + "e";                 // hired
            if (stem[^1] == stem[^2])
                yield return stem[..^1];             // shipped
        }
    }

    private static IEnumerable<string> Prefixes(string word, bool nouns)
    {
        yield return word;
        foreach (var prefix in new[] { "ber", "di", "ter", "se" })
        {
            if (word.StartsWith(prefix))
                yield return word[prefix.Length..].TrimStart('-'); // "dibayar", "di-cancel"
        }
        // The nasal prefixes swallow the first consonant: me-n-ulis (tulis), me-m-esan (pesan).
        foreach (var start in nouns ? new[] { "me", "pe" } : ["me"])
        {
            foreach (var (nasal, lost) in new[] { ("ng", "k"), ("ny", "s"), ("m", "p"), ("n", "t"), ("", "") })
            {
                if (!word.StartsWith(start + nasal))
                    continue;
                var rest = word[(start.Length + nasal.Length)..];
                yield return rest;
                yield return lost + rest;
            }
        }
    }
}
