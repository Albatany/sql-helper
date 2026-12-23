namespace MySQLPromptAssistant.PromptUi;

/// <param name="Text">Shown to the user.</param>
/// <param name="Insert">SQL for the client's input line, without line breaks.</param>
/// <param name="AskSecret">The prompt for a line that is shown as asterisks, such as an API key.</param>
public sealed record AssistantAction(string Text, string? Insert = null, bool Close = false, string? AskSecret = null);

public interface IAssistant
{
    /// <summary>Stands before the request and says which mode answers it.</summary>
    string Prompt { get; }
    string Opening();

    /// <param name="secret">The line answers <see cref="AssistantAction.AskSecret"/>.</param>
    /// <param name="cancel">The user gives up waiting.</param>
    Task<AssistantAction> SubmitAsync(string line, bool secret, CancellationToken cancel);

    /// <summary>Picks the wording in the language the user is writing in.</summary>
    string Say(string indonesian, string english);

    /// <summary>The user changed the inserted SQL before running it.</summary>
    void InsertedSqlEdited();

    /// <summary>One line of client output. Called for every line, so it must be quick.</summary>
    void ClientPrinted(string line);
}
