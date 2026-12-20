namespace MySQLPromptAssistant.Core.Normalization;

public static class InputNormalizer
{
    /// <summary>Makes typographic punctuation and white space plain. Casing is kept: quoted values need it.</summary>
    public static string Normalize(string input) => new([.. input.Trim().Select(c => c switch
    {
        '‘' or '’' or '‛' => '\'',
        '“' or '”' or '„' => '"',
        '–' or '—' or '−' => '-',
        _ when char.IsWhiteSpace(c) || char.IsControl(c) => ' ',
        _ => c,
    })]);
}
