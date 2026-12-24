using JustGitNet.Access;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class CherryModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options)
    : BranchPairModel(access, repos, reader, options)
{
    /// <summary>Null when there is nothing to compare: too few branches, or the same one twice.</summary>
    public MissingCommits? Missing { get; private set; }

    public async Task<IActionResult> OnGetAsync(string owner, string repo, string? branch, string? into, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct) || !Choose(branch, into))
        {
            return NotFound();
        }

        if (Branch is not null && Into is not null && Branch != Into)
        {
            Missing = await Reader.ListMissingAsync(DiskPath, Branch, Into, ct: ct);
        }

        return Page();
    }
}
