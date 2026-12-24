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
    : BranchPairModel(access, repos, reader, options)
{
    /// <summary>Null when there is nothing to compare: too few branches, or the same one twice.</summary>
    public MergePreview? Preview { get; private set; }

    public async Task<IActionResult> OnGetAsync(string owner, string repo, string? branch, string? into, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct) || !Choose(branch, into))
        {
            return NotFound();
        }

        if (Branch is not null && Into is not null && Branch != Into)
        {
            Preview = await Reader.PreviewMergeAsync(DiskPath, Branch, Into, ct);
            await journey.ReachAsync(HttpContext.CurrentUser(), Station.Preview);
        }

        return Page();
    }
}
