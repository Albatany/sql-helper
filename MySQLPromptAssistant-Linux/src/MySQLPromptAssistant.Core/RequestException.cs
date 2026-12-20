namespace MySQLPromptAssistant.Core;

public enum DiagnosticCode
{
    Grammar, UnknownWord, UnknownTable, UnknownColumn, AmbiguousColumn, AmbiguousTable, MissingTable, MissingValue, InvalidValue,
    NoRelationship, AmbiguousRelationship, InvalidGrouping, Ambiguous, NoContext, StaleContext, Unsupported,
}

/// <summary>A request that cannot be turned into SQL. The message is shown to the user as is.</summary>
public sealed class RequestException(DiagnosticCode code, string message) : Exception(message)
{
    public DiagnosticCode Code { get; } = code;
}
