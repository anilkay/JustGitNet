using System.Buffers;
using JustGitNet.Data;

namespace JustGitNet.Access;

/// <summary>A branch rule's pattern: a branch name, or a prefix followed by a single "*" at the end.</summary>
public static class BranchPattern
{
    /// <summary>The most a rule can ask for before a pull request is merged.</summary>
    public const int MaxApprovals = 5;

    /// <summary>So many different checks can be asked for as well.</summary>
    public const int MaxChecks = 10;

    public const int MaxLength = 200;

    private static readonly SearchValues<char> Forbidden = SearchValues.Create(" ~^:?*[\\");

    /// <summary>Accepts what git would accept as a branch name, whether or not such a branch exists.</summary>
    public static bool IsValid(string pattern)
    {
        if (pattern.Length is 0 or > MaxLength)
        {
            return false;
        }

        var isPrefix = pattern.EndsWith('*');
        var name = isPrefix ? pattern[..^1] : pattern;
        if (name.Length == 0)
        {
            return true;
        }

        if (name.AsSpan().ContainsAny(Forbidden)
            || name.Any(char.IsControl)
            || name.Contains("..", StringComparison.Ordinal)
            || name.Contains("@{", StringComparison.Ordinal)
            || name[0] == '-'
            || name.StartsWith("refs/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // What follows a prefix is unknown, so its last part is only checked for how it begins.
        var parts = name.Split('/');
        return parts.Index().All(part => part.Index == parts.Length - 1 && isPrefix
                ? !part.Item.StartsWith('.')
                : part.Item.Length > 0 && !part.Item.StartsWith('.') && !part.Item.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
            && (isPrefix || (name != "@" && !name.EndsWith('.')));
    }

    /// <summary>
    /// The one rule that applies to a branch: its exact name first, then the longest prefix. Case is
    /// ignored because on a case-insensitive disk "MAIN" and "main" are the same branch.
    /// </summary>
    public static BranchRule? FindBest(IEnumerable<BranchRule> rules, string branch) =>
        rules.Where(rule => Matches(rule.Pattern, branch))
            .OrderByDescending(rule => !rule.Pattern.EndsWith('*'))
            .ThenByDescending(rule => rule.Pattern.Length)
            .FirstOrDefault();

    private static bool Matches(string pattern, string branch) =>
        pattern.EndsWith('*')
            ? branch.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
            : branch.Equals(pattern, StringComparison.OrdinalIgnoreCase);
}
