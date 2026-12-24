using JustGitNet.Access;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class CommitModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options)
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
        return Page();
    }
}
