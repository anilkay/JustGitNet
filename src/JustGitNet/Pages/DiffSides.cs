namespace JustGitNet.Pages;

/// <summary>Where the files of a change can be opened: the pages of a repository, and the commits before and after.</summary>
public sealed record DiffSides(string RepoPath, string? Before, string After)
{
    /// <summary>The page is "files" or "raw".</summary>
    public string Link(string page, string commit, string path) =>
        $"{RepoPath}/{page}/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}?commit={commit}";
}
