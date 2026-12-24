using JustGitNet.Access;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

/// <summary>A page about a file or folder, as it is on a branch or was at a commit.</summary>
public abstract class PathPageModel(
    AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, FileReader files)
    : RepoPageModel(access, repos, reader, options)
{
    /// <summary>The branch looked at; null while the repository is empty, or when only a commit is named.</summary>
    public BranchInfo? Branch { get; protected set; }

    /// <summary>The commit looked at, if it is not simply the branch's last one.</summary>
    public CommitDetail? Commit { get; private set; }

    /// <summary>Without a slash at either end; empty for the top folder.</summary>
    public string FilePath { get; private set; } = "";

    /// <summary>What is at the path, or null if nothing is.</summary>
    public TreeEntry? Entry { get; private set; }

    protected FileReader Files => files;

    /// <summary>The commit whose files are shown.</summary>
    protected string Tip => Commit?.Info.Id ?? Branch!.Tip;

    /// <summary>Address of a file or folder at the same moment. The page is "files" or "raw".</summary>
    public string LinkTo(string path, string page = "files") => LinkTo(path, page, Branch, Commit?.Info.Id);

    protected string LinkTo(string path, string page, BranchInfo? branch, string? commit)
    {
        var parts = path.Length == 0 ? "" : "/" + string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        string?[] query = [branch is null ? null : $"branch={Uri.EscapeDataString(branch.Name)}", commit is null ? null : $"commit={commit}"];
        return $"{Path}/{page}{parts}?{string.Join('&', query.OfType<string>())}";
    }

    /// <summary>
    /// Finds what the address names; without a branch or commit, on the default branch. False if the repository, the branch
    /// or the commit is unknown; the page must then answer 404. The path may still lead to nothing.
    /// </summary>
    protected async Task<bool> FindAsync(string owner, string repo, string? path, string? branch, string? commit, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct))
        {
            return false;
        }

        // Only a branch from the list and a commit that is found are accepted, so text from the address never becomes one.
        Commit = string.IsNullOrEmpty(commit) ? null : await Reader.FindCommitAsync(DiskPath, commit, ct);
        Branch = string.IsNullOrEmpty(branch) ? (Commit is null ? Branches.FirstOrDefault() : null) : Branches.FirstOrDefault(b => b.Name == branch);
        if (Commit is null && !string.IsNullOrEmpty(commit) || Branch is null && !string.IsNullOrEmpty(branch))
        {
            return false;
        }

        FilePath = path?.TrimEnd('/') ?? "";
        Entry = Commit is null && Branch is null ? null : await files.FindAsync(DiskPath, Tip, FilePath, ct);
        return true;
    }
}
