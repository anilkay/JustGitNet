using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Learning;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class MergePreviewModel(
    AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, Journey journey)
    : RepoPageModel(access, repos, reader, options)
{
    public BranchInfo? Branch { get; private set; }

    public BranchInfo? Into { get; private set; }

    /// <summary>Null when there is nothing to compare: too few branches, or the same one twice.</summary>
    public MergePreview? Preview { get; private set; }

    public async Task<IActionResult> OnGetAsync(string owner, string repo, string? branch, string? into, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct))
        {
            return NotFound();
        }

        // Only branches from the list are accepted, so the text from the address never reaches git.
        Into = string.IsNullOrEmpty(into) ? Branches.FirstOrDefault() : Branches.FirstOrDefault(b => b.Name == into);
        Branch = string.IsNullOrEmpty(branch) ? Branches.FirstOrDefault(b => b != Into) : Branches.FirstOrDefault(b => b.Name == branch);
        if (Into is null && !string.IsNullOrEmpty(into) || Branch is null && !string.IsNullOrEmpty(branch))
        {
            return NotFound();
        }

        if (Branch is not null && Into is not null && Branch != Into)
        {
            Preview = await Reader.PreviewMergeAsync(DiskPath, Branch, Into, ct);
            await journey.ReachAsync(HttpContext.CurrentUser().Id, Station.Preview);
        }

        return Page();
    }
}
