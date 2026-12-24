using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Learning;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class CommitModel(
    AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, Journey journey)
    : RepoPageModel(access, repos, reader, options)
{
    public CommitDetail Commit { get; private set; } = null!;

    public CommitDiff Diff { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(string owner, string repo, string id, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct) || await Reader.FindCommitAsync(DiskPath, id, ct) is not { } commit)
        {
            return NotFound();
        }

        Commit = commit;
        Diff = await Reader.ReadDiffAsync(DiskPath, commit, ct);
        await journey.ReachAsync(HttpContext.CurrentUser().Id, Station.Commit);
        return Page();
    }
}
