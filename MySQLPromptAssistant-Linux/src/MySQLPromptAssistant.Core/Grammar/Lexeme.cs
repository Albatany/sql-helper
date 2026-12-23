using MySQLPromptAssistant.Core.EntityRecognition;
using MySQLPromptAssistant.Core.Normalization;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.Tokenization;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.Grammar;

/// <summary>One meaningful unit of a request: a vocabulary phrase, a schema entity, a value, a period or a symbol.</summary>
internal sealed record Lexeme(string Text)
{
    public Concept? Concept { get; init; }
    public string? ImpliedColumn { get; init; }
    public IReadOnlyList<TableInfo> Tables { get; init; } = [];
    public IReadOnlyList<ColumnMatch> Columns { get; init; } = [];
    public IReadOnlyList<ValueMatch> Values { get; init; } = [];
    public decimal? Number { get; init; }

    /// <summary>The multiplier word in the number: 1,000,000 for "5 juta". Lets "4 sampai 6 juta" share it.</summary>
    public decimal Multiplier { get; init; } = 1;
    public Period? Period { get; init; }
    public string? Quoted { get; init; }
    public string? Symbol { get; init; }

    public bool IsEntity => Tables.Count > 0 || Columns.Count > 0;
    public bool IsUnknown => Concept is null && !IsEntity && Values.Count == 0 && Number is null && Period is null && Quoted is null && Symbol is null;

    /// <summary>A verb made from a table name: "memesan", "dipesan", "ordered".</summary>
    public bool Verb { get; init; }

    /// <summary>"penjualan" where the table is called pesanan.</summary>
    public bool Sales { get; init; }

    /// <summary>"Budi's": the name says whose the next column is.</summary>
    public bool Possessive { get; init; }

    /// <summary>An unknown word with a capital letter is most likely a name: "Jakarta".</summary>
    public bool IsName => IsUnknown && char.IsUpper(Text[0]);
}

internal sealed class Lexer(VocabularyData vocabulary, EntityMatcher entities, DateOnly today)
{
    private readonly PeriodReader _periods = new(vocabulary, today);
    private int _indonesian, _english;

    /// <summary>The language most recognised words belong to; null when there is no majority.</summary>
    public Language? Language => _indonesian > _english ? Core.Language.Indonesian : _english > _indonesian ? Core.Language.English : null;

    public List<Lexeme> Analyze(IEnumerable<Token> tokens)
    {
        var words = tokens.SelectMany(Expand).ToList();
        // "nomor telepon", "no hp" and "phone number" are the phone, unless a column has both words. "No phone" means there is none.
        for (int i = words.Count - 1; i >= 0; i--)
        {
            if (words[i].Lower.StartsWith("no.") && entities.IsPhone(words[i].Lower[3..]))
                words[i] = words[i] with { Text = words[i].Text[3..], Lower = words[i].Lower[3..] };
            if (words[i].Lower is "no" && i + 2 < words.Count && words[i + 1].Text == "." && entities.IsPhone(words[i + 2].Lower))
                words.RemoveAt(i + 1);
            bool before = words[i].Lower is "nomor" or "nomer" or "no" or "number" && i + 1 < words.Count && entities.IsPhone(words[i + 1].Lower)
                && !(words[i].Lower == "no" && words[i + 1].Lower is "phone" or "phones" or "telephone" or "telephones");
            bool after = words[i].Lower is "number" or "numbers" && i > 0 && entities.IsPhone(words[i - 1].Lower);
            if ((before || after) && entities.Match(words, before ? i : i - 1) is not { Length: > 1 })
                words.RemoveAt(i);
        }
        // "alamat email" and "full name" are one column, unless the table has a name with both words.
        for (int i = words.Count - 2; i >= 0; i--)
        {
            var second = WordForms.Light(words[i + 1].Lower).Last();
            if (vocabulary.OneWordFor(words[i].Lower, second) is not { } kept || entities.Match(words, i) is { Length: > 1 })
                continue;
            kept += words[i + 1].Lower[second.Length..]; // "nama lengkapnya"
            words[i] = words[i] with { Text = kept, Lower = kept };
            words.RemoveAt(i + 1);
        }
        var result = new List<Lexeme>();
        bool capitalised = words.TrueForAll(w => w.Kind != TokenKind.Word || char.IsUpper(w.Typed?[0] ?? w.Text[0]));
        for (int i = 0; i < words.Count;)
        {
            var (lexeme, length) = IsNameAt(words, i, result, !capitalised) ? (new(words[i].Typed ?? words[i].Text), 1) : Next(words, i, result.LastOrDefault()?.Concept, first: result.All(l => l.Concept is Concept.Noise));
            result.Add(lexeme);
            i += length;
        }
        for (int i = 0; i < result.Count; i++)
        {
            // "all columns but email" leaves something out, "under 5000 but over 3000" goes on.
            if (result[i] is { Concept: Concept.Except } but && but.Text.Equals("but", StringComparison.OrdinalIgnoreCase) && Whole(result, i) is null)
                result[i] = but with { Concept = Concept.And };
            // "semua kolom tanpa email" is about the columns, "semua pegawai tanpa email" about the rows
            else if (result[i] is { Concept: Concept.HasNo } without && without.Text.ToLowerInvariant() is "tanpa" or "without"
                && Whole(result, i > 0 && result[i - 1].Concept == Concept.And ? i - 1 : i) is Concept.ColumnNoun)
                result[i] = result[i] with { Concept = Concept.Except };
        }
        return result;
    }

    /// <summary>What "all ..." before this position is about: columns, or rows.</summary>
    private static Concept? Whole(List<Lexeme> lexemes, int end)
    {
        int i = end - 1;
        while (i >= 0 && (lexemes[i].IsEntity || lexemes[i].Values.Count > 0 || lexemes[i].Concept is Concept.Noise or Concept.Data or Concept.ColumnNoun or Concept.From))
            i--;
        return i < 0 || lexemes[i].Concept != Concept.All ? null : lexemes.Take(end).Skip(i).Any(l => l.Concept == Concept.ColumnNoun) ? Concept.ColumnNoun : Concept.Data;
    }

    /// <summary>"yg" → "yang", "don't" → "do not".</summary>
    private IEnumerable<Token> Expand(Token token)
    {
        if (token.Kind != TokenKind.Word || !vocabulary.Shorthand.TryGetValue(token.Lower, out var full))
            return [token];
        Score(full.Language, 1);
        var words = full.Expansion.Split(' ');
        return words.Select(w => token with { Text = w, Lower = w, Typed = words.Length == 1 ? token.Text : null });
    }

    private (Lexeme, int) Next(IReadOnlyList<Token> tokens, int i, Concept? before, bool first)
    {
        var token = tokens[i];
        if (token.Kind == TokenKind.Quoted)
            return (new(token.Text) { Quoted = token.Text, Period = DateOnly.TryParseExact(token.Text, "yyyy-MM-dd", out var day) ? Period.Day(day) : null }, 1);
        if (token.Kind == TokenKind.Symbol)
            return (new(token.Text) { Symbol = token.Text }, 1);

        var entity = entities.Match(tokens, i);
        if (_periods.Read(tokens, i) is var (period, periodLength) && (entity is null || entity.ByRoot || periodLength > entity.Length && !IsNumericColumn(entity)))
        {
            ScoreWords(tokens, i, periodLength);
            return (new(Join(tokens, i, periodLength)) { Period = period }, periodLength);
        }
        if (token.Kind == TokenKind.Number)
            return Number(tokens, i);
        // "who joined first" is about when, "the first 5 employees" about how many
        if (before == Concept.Happened && token.Lower is "first" or "pertama")
            return (new(token.Text) { Concept = Concept.Low, ImpliedColumn = "@date" }, 1);
        // "lebih dari sekali" is once, "mahal sekali" is very
        if (token.Lower == "sekali" && before is Concept.Gt or Concept.Ge or Concept.Lt or Concept.Le or Concept.BoundMin or Concept.BoundMax)
            return (new(token.Text) { Number = 1 }, 1);

        var (phrase, phraseLength) = token.Kind == TokenKind.Word ? Phrase(tokens, i) : (null, 0);
        // The first word is usually a command, so "pesankan" there is not the table pesanan.
        if (entity is { ByRoot: true } && (first && !vocabulary.IsSales(token.Lower) || phrase is not null))
            entity = null;
        if (entity is { Tables.Count: 0 } && phrase is not null && entity.Length == phraseLength && i + phraseLength < tokens.Count)
        {
            // A column called "jumlah" or "total": still the vocabulary word when something countable follows it.
            if (tokens[i + phraseLength].Kind == TokenKind.Number || entities.Match(tokens, i + phraseLength) is { } next && (!next.ByRoot || vocabulary.IsSales(tokens[i + phraseLength].Lower)))
                entity = null;
        }
        // "the average total of orders" is about the column, "the total of all orders" about their sum
        if (entity is { ByRoot: false } && phrase?.Concept == Concept.Sum && before is Concept.Avg or Concept.High or Concept.Low)
            (phrase, phraseLength) = (null, 0);
        var value = entities.MatchValue(tokens, i, inflected: !first && phrase is null && entity is null);
        // "total" in "total orders" is what to calculate, even if there is a total_amount
        if (value is null && !RequestParser.IsAggregateWord(phrase?.Concept))
            entity = entities.WithPartial(tokens, i, entity, alone: phrase is null && !first);
        // "nilai tertinggi" says no more than "tertinggi", unless there is a table called nilai
        if (entity is { ByRoot: false, Tables.Count: > 0 } && phrase?.Concept is Concept.High or Concept.Low or Concept.Avg && phraseLength > entity.Length)
            (phrase, phraseLength) = (null, 0);
        // A room can be 'kosong' and a book 'tersedia': the table's own word comes before the general one.
        bool state = phrase?.Concept is Concept.Zero or Concept.Available or Concept.IsNull or Concept.IsNotNull;
        if (value is { } v && (v.Length > phraseLength || state && v.Length == phraseLength) && (entity is null || v.Length > entity.Length || entity.ByRoot))
            return (new(Join(tokens, i, v.Length)) { Values = v.Values }, v.Length);
        if (entity is not null && entity.Length >= phraseLength)
            return (new(Join(tokens, i, entity.Length)) { Tables = entity.Tables, Columns = entity.Columns, Verb = entity.ByRoot && (IsVerb(token.Lower) || vocabulary.IsPurchase(token.Lower)), Sales = entity.ByRoot && vocabulary.IsSales(token.Lower) }, entity.Length);
        if (phrase is not null)
        {
            Score(phrase.Language, phraseLength);
            return (new(Join(tokens, i, phraseLength)) { Concept = phrase.Concept, ImpliedColumn = phrase.ImpliedColumn }, phraseLength);
        }
        if (vocabulary.NumberWords.TryGetValue(token.Lower, out var number))
            return Number(tokens, i, number);
        if (token.Text.EndsWith("'s") && char.IsUpper(token.Text[0]))
            return (new(token.Text[..^2]) { Possessive = true }, 1);
        if (vocabulary.TimeUnits.ContainsKey(token.Lower))
            ScoreWords(tokens, i, 1); // "per bulan"
        // "lahir" of tanggal_lahir behaves like "masuk": it introduces a date.
        return (new(token.Typed ?? token.Text) { Concept = !first && entities.NamesDate(token.Lower) ? Concept.Happened : null }, 1);
    }

    /// <summary>
    /// "bernama Made", "whose name is Max", "Putu Made": where a name stands, a word is that name even if the vocabulary knows it.
    /// Read as "made in" or "the maximum", it would silently give other rows.
    /// </summary>
    /// <param name="mixed">Not every word has a capital, so a capital says something.</param>
    private bool IsNameAt(IReadOnlyList<Token> tokens, int i, List<Lexeme> before, bool mixed)
    {
        var token = tokens[i];
        if (token.Kind != TokenKind.Word || before.Count == 0)
            return false;
        // "bernama bukan 'Budi'" and "namanya kosong" go on comparing. "Ada" is a name too, unless it is "ada kata 'x'".
        if (vocabulary.ComparesText(token.Lower) && Phrase(tokens, i) is not ({ Concept: Concept.Has }, 1))
            return false;
        bool capital = mixed && char.IsUpper(token.Typed?[0] ?? token.Text[0]);
        static bool OfText(Lexeme l) => l.Columns.Count > 0 && l.Columns.All(c => c.Column is { Kind: ColumnKind.Text, Values.Count: 0 });
        string Last(Lexeme l) => l.Text.Split(' ')[^1].ToLowerInvariant();

        var previous = before[^1];
        if (OfText(previous) && vocabulary.IsVerb(Last(previous)))
        {
            // "called" can also be about the telephone: "customers called first"
            return capital || Last(previous) != "called" && Phrase(tokens, i).Item1?.Concept is not (Concept.Noise or Concept.All or Concept.And or Concept.Or or Concept.Where or Concept.With);
        }
        if (!capital)
            return false;
        var column = previous.Concept == Concept.Eq && before.Count > 1 ? before[^2] : previous;
        return previous.IsName
            || OfText(column) && (column != previous || Last(column).EndsWith("nya") || before.Count > 1 && before[^2].Concept is Concept.With or Concept.Where or Concept.Noise);
    }

    /// <summary>"memesan", "dipesan" and "ordered", but not the noun "pemesanan".</summary>
    private static bool IsVerb(string word) => word.StartsWith("me") || word.StartsWith("di") || word.StartsWith("ber") || word.StartsWith("ter") || word.EndsWith("ed");

    /// <summary>With a numeric column called "tahun", "tahun 2020" is that column and a number.</summary>
    private static bool IsNumericColumn(EntityMatch entity) => entity.Columns.Any(c => c.Column.Kind == ColumnKind.Numeric);

    /// <summary>Longest vocabulary phrase at this position; "-nya" and "'s" are accepted on its last word ("rata-ratanya").</summary>
    private (Phrase?, int) Phrase(IReadOnlyList<Token> tokens, int start)
    {
        int available = tokens.Skip(start).TakeWhile(t => t.Kind == TokenKind.Word).Take(vocabulary.LongestPhrase).Count();
        for (int length = available; length > 0; length--)
        {
            var head = string.Concat(tokens.Skip(start).Take(length - 1).Select(t => t.Lower + " "));
            var last = tokens[start + length - 1].Lower;
            var phrase = vocabulary.Find(head + last)
                ?? (last.EndsWith("nya") ? vocabulary.Find(head + last[..^3]) : last.EndsWith("'s") ? vocabulary.Find(head + last[..^2]) : null);
            // "names ending in 'son'", but not "contracts ending in 2025". "Di toko ini" is filler, unless there is a table called toko.
            if (phrase is not null && !(phrase.Concept == Concept.EndsWith && last == "in" && tokens.ElementAtOrDefault(start + length)?.Kind != TokenKind.Quoted)
                && !(phrase.Concept == Concept.Noise && Enumerable.Range(start + 1, length - 1).Any(i => entities.Match(tokens, i) is { ByRoot: false, Tables.Count: > 0 })))
                return (phrase, length);
        }
        return (null, 0);
    }

    /// <summary>Applies multiplier words: "5 juta" = 5,000,000 and "1 juta 500 ribu" = 1,500,000.</summary>
    private (Lexeme, int) Number(IReadOnlyList<Token> tokens, int start, decimal? word = null)
    {
        decimal Multiplier(int i) =>
            i < tokens.Count && tokens[i].Kind == TokenKind.Word ? vocabulary.Multipliers.GetValueOrDefault(tokens[i].Lower) : 0;

        int pos = start;
        decimal value = word ?? tokens[pos].Number;
        decimal multiplier = Multiplier(++pos), largest = multiplier;
        if (multiplier > 0)
        {
            value *= multiplier;
            pos++;
            while (pos < tokens.Count && tokens[pos].Kind == TokenKind.Number && Multiplier(pos + 1) is > 0 and var smaller && smaller < multiplier)
            {
                value += tokens[pos].Number * smaller;
                multiplier = smaller;
                pos += 2;
            }
        }
        ScoreWords(tokens, start, pos - start);
        return (new(Join(tokens, start, pos - start)) { Number = value, Multiplier = Math.Max(1, largest) }, pos - start);
    }

    private void ScoreWords(IReadOnlyList<Token> tokens, int start, int length)
    {
        foreach (var token in tokens.Skip(start).Take(length))
            Score(vocabulary.LanguageOf(token.Lower), 1);
    }

    private void Score(Language? language, int words)
    {
        if (language == Core.Language.Indonesian)
            _indonesian += words;
        else if (language == Core.Language.English)
            _english += words;
    }

    private static string Join(IReadOnlyList<Token> tokens, int start, int length) =>
        string.Join(' ', tokens.Skip(start).Take(length).Select(t => t.Text));
}
