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
public sealed record Interpretation(SelectQuery? Query, IReadOnlyList<string> Notes, DiagnosticCode? Code = null, string? Message = null)
{
    public Confidence Confidence => Query is null ? Confidence.None : Notes.Count > 0 ? Confidence.Interpreted : Confidence.Exact;
}

/// <summary>Turns requests into queries and remembers them for follow-ups. Kept in memory only.</summary>
public sealed class AssistantSession(VocabularyData vocabulary)
{
    private const int HistoryLimit = 20;

    private readonly List<SelectQuery> _history = [];
    private EntityMatcher? _entities;
    private bool _edited;

    public DatabaseSchema? Schema { get; private set; }
    public IReadOnlyList<SelectQuery> History => _history;
    public SelectQuery? Last => _history.LastOrDefault();

    /// <summary>Loading another database clears the history, because its queries name other tables.</summary>
    public void UseSchema(DatabaseSchema schema)
    {
        if (schema.Name != Schema?.Name)
            Reset();
        Schema = schema;
        _entities = new EntityMatcher(schema, vocabulary);
    }

    public void Reset()
    {
        _history.Clear();
        _edited = false;
    }

    /// <summary>The user changed the inserted SQL by hand, so the remembered query may no longer match it.</summary>
    public void MarkEdited() => _edited = Last is not null;

    public Interpretation Interpret(string request)
    {
        try
        {
            if (Schema is null || _entities is null)
                throw new RequestException(DiagnosticCode.NoContext, "Skema database belum dimuat. Ketik :schema <nama_database>.");

            var tokens = Tokenizer.Tokenize(InputNormalizer.Normalize(request));
            var lexemes = new Lexer(vocabulary, _entities).Analyze(tokens);
            lexemes = [.. lexemes.SkipWhile(l => l.Concept is Concept.Noise)];
            var intent = IntentDetector.Detect(lexemes, Last is not null);
            if (intent == Intent.Undo)
                return Undo();
            if (intent == Intent.FollowUp && _edited)
            {
                throw new RequestException(DiagnosticCode.StaleContext,
                    "SQL terakhir sudah diubah manual, jadi tidak aman dilanjutkan. Tulis permintaan baru yang lengkap, atau ketik :reset.");
            }

            var parser = new RequestParser(Schema, _entities, lexemes);
            var query = intent == Intent.NewQuery ? parser.ParseNew() : parser.ParseFollowUp(Last!);
            QueryValidator.Validate(query, Schema);
            Remember(query);
            return new(query, [.. parser.Notes.Distinct()]);
        }
        catch (RequestException e)
        {
            return new(null, [], e.Code, e.Message);
        }
    }

    public Interpretation Undo()
    {
        if (_history.Count < 2)
            return new(null, [], DiagnosticCode.NoContext, "Tidak ada query sebelumnya.");
        _history.RemoveAt(_history.Count - 1);
        _edited = false;
        return new(Last, []);
    }

    private void Remember(SelectQuery query)
    {
        _history.Add(query);
        if (_history.Count > HistoryLimit)
            _history.RemoveAt(0);
        _edited = false;
    }
}
