using System.Text.RegularExpressions;

namespace JustGitNet.Git;

/// <summary>Those whom the last lines of a commit's message name beside its author: "Co-authored-by: Name &lt;address&gt;".</summary>
public static partial class CoAuthors
{
    public const int Max = 20;

    /// <summary>For "git log --format": what git itself takes for such lines, with \x01 between them.</summary>
    public const string Format = "%(trailers:key=Co-authored-by,valueonly,unfold,separator=%x01)";

    public const char Separator = '\u0001';

    /// <summary>The names in what Format printed. One that was cut off in the middle is left out.</summary>
    public static IReadOnlyList<string> Parse(string field, string author)
    {
        if (field.Length == 0)
        {
            return [];
        }

        var names = new List<string>();
        foreach (var part in field.Split(Separator))
        {
            if (names.Count < Max && NameOf(part) is { Length: > 0 } name && !IsSame(name, author) && !names.Exists(known => IsSame(known, name)))
            {
                names.Add(GitReader.Shorten(name));
            }
        }

        return names.Count == 0 ? [] : names;
    }

    /// <summary>The message with a line for each of them who is not in it yet. All must be "Name &lt;address&gt;", from git.</summary>
    public static string AddTo(string message, IEnumerable<string> people)
    {
        // Git looks for such lines in the last paragraph only. If there are some already, these join them.
        var text = message.TrimEnd('\n');
        var end = text.LastIndexOf("\n\n", StringComparison.Ordinal);
        string[] last = end >= 0 ? text[(end + 2)..].Split('\n') : [];
        var hasTrailers = last.Length > 0 && last.All(line => Trailer.IsMatch(line));

        // An address elsewhere in the text names nobody.
        var added = people.DistinctBy(AddressOf, StringComparer.OrdinalIgnoreCase)
            .Where(person => !hasTrailers || !last.Any(line => IsFor(line, person))).Select(person => $"Co-authored-by: {person}").ToList();
        if (added.Count == 0)
        {
            return message;
        }

        return $"{text}{(hasTrailers ? "\n" : "\n\n")}{string.Join('\n', added)}\n";
    }

    /// <summary>A text for a message, in which lines such as "Co-authored-by: ..." are quotations: only the commits say who worked on them.</summary>
    public static string Quote(string text) => Claim.Replace(text, "> $0");

    public static string AddressOf(string person) => person[(person.LastIndexOf('<') + 1)..].TrimEnd('>', ' ');

    private static string NameOf(string person)
    {
        var start = person.LastIndexOf('<');
        if (start < 0)
        {
            return person.Trim();
        }

        var name = person[..start].Trim();
        return !person.TrimEnd().EndsWith('>') ? "" : name.Length > 0 ? name : AddressOf(person).Split('@')[0].Trim();
    }

    private static bool IsFor(string line, string person) =>
        line.StartsWith("Co-authored-by:", StringComparison.OrdinalIgnoreCase) && line.Contains($"<{AddressOf(person)}>", StringComparison.OrdinalIgnoreCase);

    private static bool IsSame(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^[ \t]*[A-Za-z]+(?:-[A-Za-z]+)*-by[ \t]*:", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex Claim { get; }

    [GeneratedRegex(@"^[A-Za-z0-9-]+: \S")]
    private static partial Regex Trailer { get; }
}
