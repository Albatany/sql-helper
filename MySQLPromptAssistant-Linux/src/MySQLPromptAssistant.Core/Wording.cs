namespace MySQLPromptAssistant.Core;

public enum Language { Indonesian, English }

/// <summary>One message in both languages. Which one is shown follows the language of the request.</summary>
public readonly record struct Wording(string Id, string En)
{
    public string In(Language language) => language == Language.English ? En : Id;
}
