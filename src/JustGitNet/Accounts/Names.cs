using System.Text.RegularExpressions;

namespace JustGitNet.Accounts;

/// <summary>Rules for the names that make up addresses: /{owner}/{repo}.</summary>
public static partial class Names
{
    public const int MaxUsernameLength = 39;
    public const int MaxRepoNameLength = 100;

    // A user with one of these names would collide with the application's own addresses.
    private static readonly HashSet<string> Reserved =
        ["account", "admin", "css", "error", "health", "js", "login", "logout", "new", "repos"];

    public static bool IsValidUsername(string name) =>
        name.Length <= MaxUsernameLength && UsernamePattern().IsMatch(name) && !Reserved.Contains(name);

    public static bool IsValidRepoName(string name) =>
        name.Length <= MaxRepoNameLength
        && RepoNamePattern().IsMatch(name)
        && !name.EndsWith(".git", StringComparison.OrdinalIgnoreCase);

    // \z rather than $: the latter also accepts a trailing line break.
    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]*[a-z0-9])?\z")]
    private static partial Regex UsernamePattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*\z")]
    private static partial Regex RepoNamePattern();
}
