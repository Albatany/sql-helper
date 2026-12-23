using System.Text.Json;
using System.Text.Json.Serialization;
using MySQLPromptAssistant.Core.Normalization;

namespace MySQLPromptAssistant.Core.Vocabulary;

public enum Concept
{
    Show, Calculate, All, Data, ColumnNoun, Noise, Unit,
    Jumlah, Count, Sum, Avg, High, Low,
    Gt, Lt, Ge, Le, BoundMin, BoundMax, Eq, Ne, Not, Between, Until, In, Contains, StartsWith, EndsWith, IsNull, IsNotNull, Zero, Available, Has, HasNo, Resides,
    And, Or, Beserta, Where, With, ConditionNoun, From, Except, Happened, Times,
    GroupBy, By, OrderBy, Desc, Asc, Limit, Top, Distinct, As, JoinInner, JoinLeft, JoinRight, Including,
    Add, Remove, Replace, Into, OrderNoun, LimitNoun, GroupNoun, Undo, Then, About, Reverse,
    Unsupported,
}

public enum TimeUnit { Day, Week, Month, Year }
public enum PeriodWord { Today, Yesterday, Tomorrow, This, Previous, Next, Recent, Ago }

/// <param name="Language">Null when both languages use the phrase.</param>
/// <param name="ImpliedColumn">"termurah" ranks by a price without naming one. "@date" and "@name" stand for the table's date and name column.</param>
public sealed record Phrase(Concept Concept, Language? Language, string? ImpliedColumn);

/// <summary>Words and phrases from vocabulary.json, plus optional synonyms from the user's configuration.</summary>
public sealed class VocabularyData
{
    private readonly Dictionary<string, Phrase> _phrases = [];
    private readonly Dictionary<string, string> _synonyms = [];
    private readonly HashSet<string> _amounts, _timeOnly, _timeOrNumber, _purchases, _sales, _qualifiers, _textOperators, _verbs = [];
    private readonly Dictionary<string, string> _pairs;
    private readonly Dictionary<string, Language?> _otherWords = [];

    public IReadOnlyDictionary<string, decimal> Multipliers { get; }
    public IReadOnlyDictionary<string, decimal> NumberWords { get; }
    public IReadOnlyDictionary<string, int> Months { get; }
    /// <summary>What people say for the codes of an ENUM, by its whole list of values: "perempuan" for P in L/P.</summary>
    public IReadOnlyDictionary<string, Dictionary<string, string[]>> CodeWords { get; }
    public IReadOnlyDictionary<string, TimeUnit> TimeUnits { get; }
    public IReadOnlyDictionary<PeriodWord, string[]> PeriodWords { get; }

    /// <summary>Abbreviations and contractions with what they stand for: "yg" → "yang", "don't" → "do not".</summary>
    public IReadOnlyDictionary<string, (string Expansion, Language Language)> Shorthand { get; }
    public int LongestPhrase { get; }

    /// <summary>Single words long enough to recognise with a typing error in them.</summary>
    public IReadOnlyList<string> Words { get; }

    private VocabularyData(VocabularyFile file, IReadOnlyDictionary<string, string>? extraSynonyms)
    {
        foreach (var (concept, languages) in file.Concepts)
        {
            foreach (var (code, phrases) in languages)
            {
                var language = ParseLanguage(code);
                foreach (var phrase in phrases)
                {
                    if (!_phrases.TryGetValue(phrase, out var known))
                        _phrases[phrase] = new(concept, language, file.ImpliedColumns.GetValueOrDefault(phrase));
                    else if (known.Concept != concept)
                        throw new InvalidDataException($"vocabulary.json: '{phrase}' is listed under both {known.Concept} and {concept}");
                    else if (known.Language != language)
                        _phrases[phrase] = known with { Language = null };
                }
            }
        }
        if (file.ImpliedColumns.Keys.Concat(file.AmountOperators).Concat(file.TimeOnlyOperators).Concat(file.TimeOrNumberOperators).FirstOrDefault(p => !_phrases.ContainsKey(p)) is { } unknown)
            throw new InvalidDataException($"vocabulary.json: '{unknown}' is used but not listed under any concept");
        LongestPhrase = _phrases.Keys.Max(p => p.Split(' ').Length);

        foreach (var group in file.EntitySynonyms)
        {
            foreach (var word in group)
                _synonyms[Stem(word)] = Stem(group[0]);
        }
        foreach (var (noun, verbs) in file.EntityVerbs)
        {
            foreach (var verb in verbs)
            {
                _synonyms[Stem(verb)] = Stem(noun);
                _verbs.Add(Stem(verb));
            }
        }
        foreach (var (word, meaning) in extraSynonyms ?? new Dictionary<string, string>())
            _synonyms[Stem(word.ToLowerInvariant())] = Canonical(meaning.ToLowerInvariant());

        _amounts = [.. file.AmountOperators];
        _timeOnly = [.. file.TimeOnlyOperators];
        _timeOrNumber = [.. file.TimeOrNumberOperators];
        _purchases = [.. file.PurchaseVerbs];
        _sales = [.. file.SalesNouns];
        _qualifiers = [.. file.ColumnQualifiers];
        _pairs = file.WordPairs;
        _textOperators = [.. _phrases.Where(p => p.Value.Concept is Concept.Contains or Concept.StartsWith or Concept.EndsWith or Concept.IsNull or Concept.IsNotNull
            or Concept.Eq or Concept.Ne or Concept.Not or Concept.In or Concept.Has or Concept.HasNo).Select(p => p.Key.Split(' ')[0])];
        PurchaseTables = file.PurchaseTables;
        Shorthand = file.Shorthand.SelectMany(l => l.Value.Select(s => (s.Key, Value: (s.Value, ParseLanguage(l.Key))))).ToDictionary(s => s.Key, s => s.Value);
        Multipliers = Merge(file.Multipliers);
        NumberWords = Merge(file.NumberWords);
        Months = Merge(file.Months);
        TimeUnits = Merge(file.TimeUnits);
        CodeWords = file.CodeWords;
        PeriodWords = Enum.GetValues<PeriodWord>().ToDictionary(k => k, k => file.PeriodWords.Values.SelectMany(l => l[k]).ToArray());
        foreach (var (code, kinds) in file.PeriodWords)
            Remember(kinds.Values.SelectMany(p => p).SelectMany(p => p.Split(' ')), code);
        Words = [.. _phrases.Keys.SelectMany(p => p.Split(' ')).Concat(TimeUnits.Keys).Concat(Months.Keys).Where(w => w.Length >= 4).Distinct()];
    }

    private Dictionary<string, T> Merge<T>(Dictionary<string, Dictionary<string, T>> languages)
    {
        var all = new Dictionary<string, T>();
        foreach (var (code, words) in languages)
        {
            foreach (var (word, value) in words)
                all[word] = value;
            Remember(words.Keys, code);
        }
        return all;
    }

    private void Remember(IEnumerable<string> words, string code)
    {
        foreach (var word in words)
            _otherWords[word] = _otherWords.TryGetValue(word, out var known) && known != ParseLanguage(code) ? null : ParseLanguage(code);
    }

    /// <summary>The language of a month, a number word or a word such as "bulan" or "yesterday"; null when both use it.</summary>
    public Language? LanguageOf(string word) => _otherWords.GetValueOrDefault(word);

    public static VocabularyData Load(IReadOnlyDictionary<string, string>? extraSynonyms = null)
    {
        using var stream = typeof(VocabularyData).Assembly.GetManifestResourceStream("vocabulary.json")!;
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
        return new VocabularyData(JsonSerializer.Deserialize<VocabularyFile>(stream, options)!, extraSynonyms);
    }

    public Phrase? Find(string phrase) => _phrases.GetValueOrDefault(phrase);

    /// <summary>"terjual" and "bought" speak of the table of orders or sales, whatever it is called.</summary>
    public bool IsPurchase(string word) => WordForms.Light(word).Any(_purchases.Contains);

    /// <summary>"total penjualan" and "sales in May", when the schema calls them pesanan or orders.</summary>
    public bool IsSales(string word) => WordForms.Light(word).Any(w => _sales.Contains(Stem(w)));
    public IReadOnlyList<string> PurchaseTables { get; }

    /// <summary>"email address" and "alamat email" are the email, "full name" the name.</summary>
    public string? OneWordFor(string first, string second) => _pairs.GetValueOrDefault($"{first} {second}");

    /// <summary>"nama depan", "kota asal": the second word belongs to the name of the column, it is not its value.</summary>
    public bool IsQualifier(string word) => WordForms.Light(word.ToLowerInvariant()).Any(_qualifiers.Contains);

    /// <summary>Words that can follow a text column to compare it: "kosong", "mengandung", "starts".</summary>
    public bool ComparesText(string word) => _textOperators.Contains(word);

    /// <summary>A word that changes nothing in the query. Correcting a word to one of these would drop what the user typed.</summary>
    public bool IsSkipped(string word) => Find(word)?.Concept is Concept.Noise or Concept.Show or Concept.All or Concept.Data or Concept.ColumnNoun or Concept.And
        or Concept.Beserta or Concept.Then or Concept.Unit;

    /// <summary>"pesanan di atas 1000" is about what an order is worth, "lebih dari 3 pesanan" about how many there are.</summary>
    public bool IsAmount(string phrase) => _amounts.Contains(phrase.ToLowerInvariant());

    /// <summary>"setelah" and "since" speak of time and never of amounts.</summary>
    public bool IsTimeOnly(string phrase) => _timeOnly.Contains(phrase.ToLowerInvariant());

    /// <summary>After these words a bare 2020 can be a year; after "lebih dari" it is an amount.</summary>
    public bool AllowsTime(string phrase) => IsTimeOnly(phrase) || _timeOrNumber.Contains(phrase.ToLowerInvariant());

    /// <summary>The form used to compare a word with a schema name: singular, with synonyms merged.</summary>
    public string Canonical(string word)
    {
        var stem = Stem(word);
        return _synonyms.GetValueOrDefault(stem, stem);
    }

    /// <summary>"earn" stands for salary, but "employees earn" is a table and a column, never one name.</summary>
    public bool IsVerb(string word) => _verbs.Contains(Stem(word));

    /// <summary>Every known synonym of a schema word, in its canonical form.</summary>
    public IEnumerable<string> SynonymsOf(string canonical) => _synonyms.Where(s => s.Value == canonical).Select(s => s.Key);

    /// <summary>Drops an English plural. Applied to both sides of a comparison, so "kelas" still equals "kelas".</summary>
    public static string Stem(string word) =>
        word.Length > 4 && word.EndsWith("ies") ? word[..^3] + "y"
        : word.Length > 3 && word.EndsWith('s') && !word.EndsWith("ss") ? word[..^1]
        : word;

    private static Language ParseLanguage(string code) => code switch
    {
        "id" => Language.Indonesian,
        "en" => Language.English,
        _ => throw new InvalidDataException($"vocabulary.json: unknown language '{code}'"),
    };

    private sealed record VocabularyFile(
        Dictionary<Concept, Dictionary<string, string[]>> Concepts,
        Dictionary<string, string> ImpliedColumns,
        string[] AmountOperators,
        string[] TimeOnlyOperators,
        string[] TimeOrNumberOperators,
        Dictionary<string, Dictionary<string, string>> Shorthand,
        string[][] EntitySynonyms,
        Dictionary<string, string[]> EntityVerbs,
        string[] PurchaseVerbs,
        string[] SalesNouns,
        string[] PurchaseTables,
        Dictionary<string, string> WordPairs,
        string[] ColumnQualifiers,
        Dictionary<string, Dictionary<string, string[]>> CodeWords,
        Dictionary<string, Dictionary<string, int>> Months,
        Dictionary<string, Dictionary<string, TimeUnit>> TimeUnits,
        Dictionary<string, Dictionary<PeriodWord, string[]>> PeriodWords,
        Dictionary<string, Dictionary<string, decimal>> Multipliers,
        Dictionary<string, Dictionary<string, decimal>> NumberWords);
}
