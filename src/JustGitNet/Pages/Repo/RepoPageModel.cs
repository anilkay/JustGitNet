using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

/// <summary>What the pages of one repository have in common, including its header.</summary>
public abstract class RepoPageModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options) : PageModel
{
    public RepoAccess Access { get; private set; } = null!;

    public IReadOnlyList<BranchInfo> Branches { get; private set; } = [];

    /// <summary>Address of the repository's pages, without a slash at the end.</summary>
    public string Path => $"/{FullName}";

    public string FullName => $"{Access.Repo.Owner.Username}/{Access.Repo.Name}";

    public string CloneUrl =>
        $"{(string.IsNullOrWhiteSpace(options.Value.PublicUrl) ? $"{Request.Scheme}://{Request.Host}" : options.Value.PublicUrl.Trim().TrimEnd('/'))}{Path}.git";

    protected GitReader Reader => reader;

    protected string DiskPath => repos.PathOf(Access.Repo.Id);

    /// <summary>False if there is nothing here for this user; the page must then answer 404.</summary>
    protected async Task<bool> LoadAsync(string owner, string repo, CancellationToken ct)
    {
        if (await access.FindAsync(HttpContext.CurrentUser(), owner, repo, ct) is not { } found)
        {
            return false;
        }

        Access = found;
        Branches = await reader.ListBranchesAsync(DiskPath, ct);
        return true;
    }
}
