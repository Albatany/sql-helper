using System.Text.Json;
using System.Text.Json.Serialization;

namespace MySQLPromptAssistant.Core.Vocabulary;

public enum Concept
{
    Show, Calculate, All, Data, ColumnNoun, Noise,
    Jumlah, Count, Sum, Avg, High, Low,
    Gt, Lt, Ge, Le, BoundMin, BoundMax, Eq, Ne, Not, Between, Until, In, Contains, StartsWith, EndsWith, IsNull, IsNotNull, HasNo,
    And, Or, Beserta, Where, With, ConditionNoun, From, GroupBy, By, OrderBy, Desc, Asc, Limit, Top, Distinct, As,
    JoinInner, JoinLeft, JoinRight, Including,
    Add, Remove, Replace, Into, OrderNoun, LimitNoun, GroupNoun, Undo, Then,
    Unsupported,
}

/// <summary>Words and phrases from vocabulary.json, plus optional synonyms from the user's configuration.</summary>
public sealed class VocabularyData
{
    private readonly Dictionary<string, Concept> _phrases = [];
    private readonly Dictionary<string, string> _synonyms = [];

    public IReadOnlyDictionary<string, decimal> Multipliers { get; }
    public IReadOnlyDictionary<string, decimal> NumberWords { get; }
    public int LongestPhrase { get; }

    private VocabularyData(VocabularyFile file, IReadOnlyDictionary<string, string>? extraSynonyms)
    {
        foreach (var (name, phrases) in file.Concepts)
        {
            foreach (var phrase in phrases)
            {
                if (!_phrases.TryAdd(phrase, name))
                    throw new InvalidDataException($"vocabulary.json: '{phrase}' is listed under both {_phrases[phrase]} and {name}");
            }
        }
        LongestPhrase = _phrases.Keys.Max(p => p.Split(' ').Length);

        foreach (var group in file.EntitySynonyms)
        {
            foreach (var word in group)
                _synonyms[Stem(word)] = Stem(group[0]);
        }
        foreach (var (word, meaning) in extraSynonyms ?? new Dictionary<string, string>())
            _synonyms[Stem(word.ToLowerInvariant())] = Canonical(meaning.ToLowerInvariant());

        Multipliers = file.Multipliers;
        NumberWords = file.NumberWords;
    }

    public static VocabularyData Load(IReadOnlyDictionary<string, string>? extraSynonyms = null)
    {
        using var stream = typeof(VocabularyData).Assembly.GetManifestResourceStream("vocabulary.json")!;
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
        return new VocabularyData(JsonSerializer.Deserialize<VocabularyFile>(stream, options)!, extraSynonyms);
    }

    public Concept? Find(string phrase) => _phrases.TryGetValue(phrase, out var c) ? c : null;

    /// <summary>The form used to compare a word with a schema name: singular, with synonyms merged.</summary>
    public string Canonical(string word)
    {
        var stem = Stem(word);
        return _synonyms.GetValueOrDefault(stem, stem);
    }

    /// <summary>Drops an English plural. Applied to both sides of a comparison, so "kelas" still equals "kelas".</summary>
    public static string Stem(string word) =>
        word.Length > 4 && word.EndsWith("ies") ? word[..^3] + "y"
        : word.Length > 3 && word.EndsWith('s') && !word.EndsWith("ss") ? word[..^1]
        : word;

    private sealed record VocabularyFile(
        Dictionary<Concept, string[]> Concepts,
        string[][] EntitySynonyms,
        Dictionary<string, decimal> Multipliers,
        Dictionary<string, decimal> NumberWords);
}
