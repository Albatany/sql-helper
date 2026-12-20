using MySQLPromptAssistant.Core.EntityRecognition;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.Tokenization;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.Grammar;

/// <summary>One meaningful unit of a request: a vocabulary phrase, a schema entity, a value or a symbol.</summary>
internal sealed record Lexeme(string Text)
{
    public Concept? Concept { get; init; }
    public IReadOnlyList<TableInfo> Tables { get; init; } = [];
    public IReadOnlyList<ColumnMatch> Columns { get; init; } = [];
    public decimal? Number { get; init; }
    public string? Quoted { get; init; }
    public string? Symbol { get; init; }

    public bool IsEntity => Tables.Count > 0 || Columns.Count > 0;
    public bool IsUnknown => Concept is null && !IsEntity && Number is null && Quoted is null && Symbol is null;
}

internal sealed class Lexer(VocabularyData vocabulary, EntityMatcher entities)
{
    public List<Lexeme> Analyze(IReadOnlyList<Token> tokens)
    {
        var result = new List<Lexeme>();
        for (int i = 0; i < tokens.Count;)
        {
            var (lexeme, length) = Next(tokens, i);
            result.Add(lexeme);
            i += length;
        }
        return result;
    }

    private (Lexeme, int) Next(IReadOnlyList<Token> tokens, int i)
    {
        var token = tokens[i];
        switch (token.Kind)
        {
            case TokenKind.Quoted:
                return (new(token.Text) { Quoted = token.Text }, 1);
            case TokenKind.Symbol:
                return (new(token.Text) { Symbol = token.Text }, 1);
            case TokenKind.Number:
                return Number(tokens, i);
        }

        var (concept, phraseLength) = token.Kind == TokenKind.Word ? Phrase(tokens, i) : (null, 0);
        var entity = entities.Match(tokens, i);
        if (entity is not null && concept is not null && entity.Length == phraseLength && i + phraseLength < tokens.Count)
        {
            // A column called "jumlah" or "total": still the vocabulary word when something countable follows it.
            var next = tokens[i + phraseLength];
            if (next.Kind == TokenKind.Number || entities.Match(tokens, i + phraseLength) is not null)
                entity = null;
        }
        if (entity is not null && entity.Length >= phraseLength)
            return (new(Join(tokens, i, entity.Length)) { Tables = entity.Tables, Columns = entity.Columns }, entity.Length);
        if (concept is not null)
            return (new(Join(tokens, i, phraseLength)) { Concept = concept }, phraseLength);
        if (vocabulary.NumberWords.TryGetValue(token.Lower, out var number))
            return Number(tokens, i, number);
        return (new(token.Text), 1);
    }

    /// <summary>Longest vocabulary phrase at this position; "-nya" is accepted on its last word ("rata-ratanya").</summary>
    private (Concept?, int) Phrase(IReadOnlyList<Token> tokens, int start)
    {
        int available = tokens.Skip(start).TakeWhile(t => t.Kind == TokenKind.Word).Take(vocabulary.LongestPhrase).Count();
        for (int length = available; length > 0; length--)
        {
            var head = string.Concat(tokens.Skip(start).Take(length - 1).Select(t => t.Lower + " "));
            var last = tokens[start + length - 1].Lower;
            var concept = vocabulary.Find(head + last) ?? (last.EndsWith("nya") ? vocabulary.Find(head + last[..^3]) : null);
            if (concept is not null)
                return (concept, length);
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
        decimal multiplier = Multiplier(++pos);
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
        return (new(Join(tokens, start, pos - start)) { Number = value }, pos - start);
    }

    private static string Join(IReadOnlyList<Token> tokens, int start, int length) =>
        string.Join(' ', tokens.Skip(start).Take(length).Select(t => t.Text));
}
