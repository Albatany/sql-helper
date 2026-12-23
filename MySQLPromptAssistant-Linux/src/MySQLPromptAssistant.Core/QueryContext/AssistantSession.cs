using MySQLPromptAssistant.Core.EntityRecognition;
using MySQLPromptAssistant.Core.Grammar;
using MySQLPromptAssistant.Core.IntentRecognition;
using MySQLPromptAssistant.Core.Normalization;
using MySQLPromptAssistant.Core.SchemaModels;
using MySQLPromptAssistant.Core.SqlAst;
using MySQLPromptAssistant.Core.SqlBuilder;
using MySQLPromptAssistant.Core.Tokenization;
using MySQLPromptAssistant.Core.Validation;
using MySQLPromptAssistant.Core.Vocabulary;

namespace MySQLPromptAssistant.Core.QueryContext;

public enum Confidence { None, Interpreted, Exact }

/// <summary>Either a query, or a diagnostic code with a message. Notes say how ambiguous words were read.</summary>
public sealed record Interpretation(SelectQuery? Query, IReadOnlyList<Wording> Notes, DiagnosticCode? Code = null, Wording? Message = null)
{
    /// <summary>What to type. After "batalkan" this can be SQL from an AI model, which has no <see cref="Query"/>.</summary>
    public CheckedSql? Sql { get; init; }
    public Confidence Confidence => Sql is null ? Confidence.None : Notes.Count > 0 ? Confidence.Interpreted : Confidence.Exact;
}

/// <param name="Query">Null for SQL from an AI model: it was checked, but not built from parts that a follow-up could change.</param>
/// <param name="Comment">What the model said about it.</param>
public sealed record HistoryEntry(CheckedSql Sql, SelectQuery? Query, string? Comment = null);

/// <summary>Turns requests into queries and remembers them for follow-ups. Kept in memory only.</summary>
/// <param name="today">The clock, for "hari ini" and "last month".</param>
public sealed class AssistantSession(VocabularyData vocabulary, Func<DateOnly>? today = null)
{
    private const int HistoryLimit = 20;
    private const int MaxCorrections = 3;

    private readonly Func<DateOnly> _today = today ?? (() => DateOnly.FromDateTime(DateTime.Now));
    private readonly List<HistoryEntry> _history = [];
    private EntityMatcher? _entities;
    private Spelling? _spelling;
    private bool _edited;

    public DatabaseSchema? Schema { get; private set; }
    public IReadOnlyList<HistoryEntry> History => _history;
    public SelectQuery? Last => _history.LastOrDefault()?.Query;

    /// <summary>The last SQL, unless the user changed it by hand and it may say something else now.</summary>
    public CheckedSql? Current => _edited ? null : _history.LastOrDefault()?.Sql;

    /// <summary>The language of the last request, which is also the language to answer in.</summary>
    public Language Language { get; set; }

    /// <summary>Loading another database clears the history, because its queries name other tables.</summary>
    public void UseSchema(DatabaseSchema schema)
    {
        if (schema.Name != Schema?.Name)
            Reset();
        Schema = schema;
        _entities = new EntityMatcher(schema, vocabulary);
        _spelling = new Spelling(_entities, vocabulary);
    }

    public void Reset()
    {
        _history.Clear();
        _edited = false;
    }

    /// <summary>The user changed the inserted SQL by hand, so the remembered query may no longer match it.</summary>
    public void MarkEdited() => _edited = _history.Count > 0;

    /// <summary>Learns the language of a request that an AI model will answer.</summary>
    public void Hear(string request)
    {
        if (_entities is null)
            return;
        var lexer = new Lexer(vocabulary, _entities, _today());
        try
        {
            lexer.Analyze(Tokenizer.Tokenize(InputNormalizer.Normalize(request)));
        }
        catch (RequestException)
        {
            // "O'Brien" is an open quote to the grammar, but no problem for a model.
        }
        Language = lexer.Language ?? Language;
    }

    public Interpretation Interpret(string request)
    {
        try
        {
            if (Schema is null || _entities is null || _spelling is null)
            {
                throw new RequestException(DiagnosticCode.NoContext, "Skema database belum dimuat. Ketik :schema <nama_database>.",
                    "No database schema is loaded. Type :schema <database_name>.");
            }
            var tokens = Tokenizer.Tokenize(InputNormalizer.Normalize(request));
            var corrections = new List<Wording>();
            var corrected = new Dictionary<string, RequestException>();
            RequestException? doubted = null;
            while (true)
            {
                try
                {
                    var result = Read(tokens, _entities, _spelling, corrected);
                    return result with { Notes = [.. corrections, .. result.Notes] };
                }
                // Only a word that made the request fail is corrected, so values and names are never touched.
                catch (RequestException e) when (e.Word is { } word && corrections.Count < MaxCorrections && _spelling.Correct(word) is { } known
                    && tokens.FindIndex(t => t.Text == word) is >= 0 and var index
                    // "pegawai tetap" is not "pegawai tetapi": what would only be skipped was typed for a reason, unless the request opens with it.
                    && (!vocabulary.IsSkipped(known) || tokens.Take(index).All(t => vocabulary.IsSkipped(t.Lower))))
                {
                    tokens[index] = tokens[index] with { Text = known, Lower = known };
                    corrected[known] = e;
                    if (!_spelling.IsName(known) && !vocabulary.IsSkipped(known))
                        doubted = e;
                    corrections.Add(new($"'{word}' dibaca sebagai '{known}'.", $"'{word}' is read as '{known}'."));
                }
                // The correction did not help either, so the user hears about the word that was typed.
                catch (RequestException e) when ((e.Word is { } word ? corrected.GetValueOrDefault(word) : doubted) is not null)
                {
                    throw e.Word is { } misread ? corrected[misread] : doubted!;
                }
            }
        }
        catch (RequestException e)
        {
            return new(null, [], e.Code, e.Wording);
        }
    }

    private Interpretation Read(List<Token> tokens, EntityMatcher entities, Spelling spelling, Dictionary<string, RequestException> corrected)
    {
        var lexer = new Lexer(vocabulary, entities, _today());
        var lexemes = lexer.Analyze(tokens);
        // A corrected word has to mean something. As a value it would replace what the user typed: "kotanya kupang" by 'kurang'.
        if (lexemes.Find(l => l.IsUnknown && corrected.ContainsKey(l.Text) && !vocabulary.TimeUnits.ContainsKey(l.Text)) is { } useless)
            throw corrected[useless.Text];
        Language = lexer.Language ?? Language;

        Intent intent;
        try
        {
            intent = IntentDetector.Detect(lexemes, Last);
        }
        catch (RequestException e) when (e.Code == DiagnosticCode.NoContext && _history.Count > 0)
        {
            throw new RequestException(DiagnosticCode.StaleContext,
                "Query terakhir ditulis oleh AI, jadi mode nlp tidak bisa mengubahnya. Tulis permintaan yang lengkap, atau kembali ke mode AI dengan :mode.",
                "An AI model wrote the last query, so the nlp mode cannot change it. Write a complete request, or go back to the AI mode with :mode.");
        }
        if (intent == Intent.Undo)
        {
            return Undo() is { } earlier ? new(earlier.Query, []) { Sql = earlier.Sql }
                : throw new RequestException(DiagnosticCode.NoContext, NoEarlierQuery.Id, NoEarlierQuery.En);
        }
        if (intent != Intent.NewQuery && _edited)
        {
            throw new RequestException(DiagnosticCode.StaleContext,
                "SQL terakhir sudah diubah manual, jadi tidak aman dilanjutkan. Tulis permintaan baru yang lengkap, atau ketik :reset.",
                "The last SQL was edited by hand, so it is not safe to continue from it. Write a new, complete request, or type :reset.");
        }
        var parser = new RequestParser(Schema!, entities, vocabulary, spelling, lexemes, Language);
        var query = intent == Intent.NewQuery ? parser.ParseNew() : parser.ParseFollowUp(Last!, inferred: intent == Intent.Continue);
        QueryValidator.Validate(query, Schema!);
        // "siapa yang gajinya tertinggi" after "pegawai di kota 'Jakarta'" may have meant the people in Jakarta.
        if (intent == Intent.NewQuery && Last is { Where: not null } last && last.From == query.From && !lexemes.Any(l => l is { Columns.Count: 0, Tables.Count: > 0 }))
            parser.Notes.Add(new("Ini query baru: kondisi query terakhir tidak ikut dipakai.", "This is a new query: the conditions of the last query are not used."));
        var sql = new CheckedSql(SqlSerializer.ToSingleLine(query), SqlSerializer.ToMultiline(query));
        Remember(new(sql, query));
        return new(query, [.. parser.Notes.Distinct()]) { Sql = sql };
    }

    public static readonly Wording NoEarlierQuery = new("Tidak ada query sebelumnya.", "There is no earlier query.");

    /// <returns>The query before the last one, which is the last one again; null if there is none.</returns>
    public HistoryEntry? Undo()
    {
        if (_history.Count < 2)
            return null;
        _history.RemoveAt(_history.Count - 1);
        _edited = false;
        return _history[^1];
    }

    public void Remember(HistoryEntry entry)
    {
        _history.Add(entry);
        if (_history.Count > HistoryLimit)
            _history.RemoveAt(0);
        _edited = false;
    }
}
