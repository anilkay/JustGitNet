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

        var now = time.GetLocalNow();
        var date = string.Create(CultureInfo.InvariantCulture, $"@{now.ToUnixTimeSeconds()} {(now.Offset < TimeSpan.Zero ? '-' : '+')}{now.Offset:hhmm}");
        string[] parents = squash ? ["-p", into] : ["-p", into, "-p", theirs];
        var commit = await git.RunAsync(
            ["--git-dir", repoPath, "commit-tree", .. parents, "-F", "-", merge.Output.Trim()],
            ct,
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

    /// <summary>Who wrote a commit, or null if git would not accept the name for a new one.</summary>
    public async Task<Person?> FindAuthorAsync(string repoPath, string id, CancellationToken ct = default)
    {
        var result = await git.RunAsync(["--git-dir", repoPath, "log", "-1", "--format=%an%x00%ae", id, "--"], ct);
        return result.ExitCode == 0 && result.Output.TrimEnd('\n').Split('\0') is [var name, var email] && name.Any(char.IsLetterOrDigit)
            ? new Person(name, email)
            : null;
    }
}
