namespace JustGitNet.Git;

/// <summary>Reads what the pages show from a repository.</summary>
public sealed class GitReader(GitRunner git)
{
    private const string BranchPrefix = "refs/heads/";

    /// <summary>
    /// Points HEAD at an existing branch if its own does not exist. Without this, a repository whose
    /// first push was "master" would clone as an empty folder.
    /// </summary>
    public async Task FixHeadAsync(string repoPath, CancellationToken ct = default)
    {
        var head = (await RunAsync(repoPath, ct, "symbolic-ref", "HEAD")).Trim();
        var branches = (await RunAsync(repoPath, ct, "for-each-ref", "--format=%(refname)", BranchPrefix))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (branches.Length == 0 || branches.Contains(head))
        {
            return;
        }

        string[] preferred = [BranchPrefix + "main", BranchPrefix + "master"];
        var target = preferred.FirstOrDefault(branches.Contains) ?? branches.Order(StringComparer.Ordinal).First();
        await RunAsync(repoPath, ct, "symbolic-ref", "HEAD", target);
    }

    private async Task<string> RunAsync(string repoPath, CancellationToken ct, params string[] args)
    {
        var result = await git.RunAsync(["--git-dir", repoPath, .. args], ct);
        return result.ExitCode == 0
            ? result.Output
            : throw new InvalidOperationException($"git {args[0]} failed: {result.Error.Trim()}");
    }
}
