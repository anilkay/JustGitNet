using System.Globalization;

namespace JustGitNet.Git;

public sealed record Person(string Name, string Email);

/// <summary>Writes the commit that a merge makes. No branch is moved.</summary>
public sealed class Merger(GitRunner git, TimeProvider time)
{
    /// <summary>
    /// Merges one commit into another. The new commit has both as parents, or, squashed, only the one merged into. Returns
    /// its id, or null if there is a conflict. Both must be ids taken from git.
    /// </summary>
    public async Task<string?> MergeAsync(
        string repoPath, string into, string theirs, bool squash, string message, Person author, Person committer, CancellationToken ct = default)
    {
        var merge = await git.RunAsync(["--git-dir", repoPath, "merge-tree", "--write-tree", "--no-messages", "--name-only", into, theirs], ct);
        if (merge.ExitCode == 1)
        {
            return null;
        }

        if (merge.ExitCode != 0)
        {
            throw new InvalidOperationException($"git merge-tree failed: {merge.Error.Trim()}");
        }

        return await CommitAsync(repoPath, merge.Output.Trim(), squash ? [into] : [into, theirs], message, author, committer, ct);
    }

    /// <summary>Commits a tree that is already written, now.</summary>
    public async Task<string> CommitAsync(
        string repoPath, string tree, IReadOnlyList<string> parents, string message, Person author, Person committer, CancellationToken ct = default,
        string? objectFolder = null)
    {
        var now = time.GetLocalNow();
        var date = string.Create(CultureInfo.InvariantCulture, $"@{now.ToUnixTimeSeconds()} {(now.Offset < TimeSpan.Zero ? '-' : '+')}{now.Offset:hhmm}");
        var commit = await git.RunAsync(
            ["--git-dir", repoPath, "commit-tree", .. parents.SelectMany(parent => new[] { "-p", parent }), "-F", "-", tree],
            ct,
            objectFolder: objectFolder,
            input: message,
            environment: new Dictionary<string, string>
            {
                ["GIT_AUTHOR_NAME"] = author.Name,
                ["GIT_AUTHOR_EMAIL"] = author.Email,
                ["GIT_AUTHOR_DATE"] = date,
                ["GIT_COMMITTER_NAME"] = committer.Name,
                ["GIT_COMMITTER_EMAIL"] = committer.Email,
                ["GIT_COMMITTER_DATE"] = date,
            });
        return commit.ExitCode == 0
            ? commit.Output.Trim()
            : throw new InvalidOperationException($"git commit-tree failed: {commit.Error.Trim()}");
    }

    /// <summary>Everybody but one who worked on the commits that one id has and another lacks, as "Name &lt;address&gt;".</summary>
    public async Task<IReadOnlyList<string>> ListPeopleAsync(string repoPath, string from, string into, Person without, CancellationToken ct = default)
    {
        const int maxCommits = 1000;
        const int maxPeople = 50;
        var result = await git.RunAsync(
            ["--git-dir", repoPath, "log", "--reverse", $"--format=%an <%ae>%x01{CoAuthors.Format}", $"-n{maxCommits}", from, "^" + into, "--"], ct);
        return result.ExitCode != 0
            ? throw new InvalidOperationException($"git log failed: {result.Error.Trim()}")
            : [.. result.Output.Split(['\n', CoAuthors.Separator], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(person => person.IndexOf('<') is var start and > 0 && person.EndsWith('>') && person.LastIndexOf('<') == start && person.IndexOf('>') == person.Length - 1)
                .DistinctBy(CoAuthors.AddressOf, StringComparer.OrdinalIgnoreCase)
                .Where(person => CoAuthors.AddressOf(person) is { Length: > 0 } address && !address.Equals(without.Email, StringComparison.OrdinalIgnoreCase))
                .Take(maxPeople)];
    }

    /// <summary>Who wrote a commit, or null if git would not accept the name for a new one.</summary>
    public async Task<Person?> FindAuthorAsync(string repoPath, string id, CancellationToken ct = default)
    {
        var result = await git.RunAsync(["--git-dir", repoPath, "log", "-1", "--format=%an%x00%ae", id, "--"], ct);
        return result.ExitCode == 0 && result.Output.TrimEnd('\n').Split('\0') is [var name, var email] && name.Any(char.IsLetterOrDigit)
            ? new Person(name, email)
            : null;
    }
}
