using System.Globalization;

namespace JustGitNet.Pages;

/// <summary>The sign of a person: the first letters of the name, in one of the colours of the lines.</summary>
public static class Avatar
{
    private const int Colours = 6;

    /// <summary>"Ayşe Öztürk" is "AÖ", "ali" is "A".</summary>
    public static string InitialsOf(string name)
    {
        var words = name.Split([' ', '.', '-', '_'], StringSplitOptions.RemoveEmptyEntries).Where(word => char.IsLetterOrDigit(word, 0)).ToList();
        return words.Count switch
        {
            0 => "?",
            1 => First(words[0]),
            _ => First(words[0]) + First(words[^1]),
        };
    }

    /// <summary>The same for a name on every page and after every start.</summary>
    public static int ColourOf(string name) =>
        (int)(name.Aggregate(2166136261u, (hash, c) => (hash ^ c) * 16777619) % Colours);

    // The program knows no languages (see FileSize), and only in Turkish an "i" becomes an "İ".
    private static string First(string word) => word[0] == 'i' ? "İ" : StringInfo.GetNextTextElement(word).ToUpperInvariant();
}
