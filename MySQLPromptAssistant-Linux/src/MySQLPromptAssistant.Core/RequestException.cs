namespace MySQLPromptAssistant.Core;

public enum DiagnosticCode
{
    Grammar, UnknownWord, UnknownTable, UnknownColumn, AmbiguousColumn, AmbiguousTable, MissingTable, MissingValue, InvalidValue,
    NoRelationship, AmbiguousRelationship, InvalidGrouping, Ambiguous, NoContext, StaleContext, Unsupported, UnsafeSql,
}

/// <summary>A request that cannot be turned into SQL. The wording is shown to the user as is.</summary>
public sealed class RequestException(DiagnosticCode code, string id, string en) : Exception(en)
{
    public DiagnosticCode Code { get; } = code;
    public Wording Wording { get; } = new(id, en);

    /// <summary>The word that was not understood, so that a typing error can be corrected.</summary>
    public string? Word { get; init; }
}
