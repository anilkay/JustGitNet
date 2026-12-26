namespace JustGitNet.Web;

/// <summary>For names and the like, which stand among other words on a page, in a log or in what an agent reads.</summary>
public static class PlainText
{
    /// <summary>Whether a character ends the line, or changes how those around it look, and is not seen itself.</summary>
    public static bool IsHidden(char c) => char.IsControl(c) || c is '\u2028' or '\u2029' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    /// <summary>The same text on one line, with a space for each of those.</summary>
    public static string Line(string text) => text.Any(IsHidden) ? string.Concat(text.Select(c => IsHidden(c) ? ' ' : c)) : text;
}
