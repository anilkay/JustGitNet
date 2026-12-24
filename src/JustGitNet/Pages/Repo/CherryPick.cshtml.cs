using JustGitNet.Access;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class CherryPickModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options)
    : RepoPageModel(access, repos, reader, options)
{
    public CommitDetail Commit { get; private set; } = null!;

    /// <summary>Null only in a repository that has tags but no branches.</summary>
    public BranchInfo? Into { get; private set; }

    /// <summary>Null when the branch already contains the commit.</summary>
    public PickPreview? Preview { get; private set; }

    public async Task<IActionResult> OnGetAsync(string owner, string repo, string id, string? into, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct) || await Reader.FindCommitAsync(DiskPath, id, ct) is not { } commit)
        {
            return NotFound();
        }

        // Only a branch from the list is accepted, so the text from the address never reaches git.
        Commit = commit;
        var without = await Reader.ListBranchesWithoutAsync(DiskPath, commit.Info.Id, ct);
        Into = string.IsNullOrEmpty(into)
            ? Branches.FirstOrDefault(b => without.Contains(b.Name)) ?? Branches.FirstOrDefault()
            : Branches.FirstOrDefault(b => b.Name == into);
        if (Into is null && !string.IsNullOrEmpty(into))
        {
            return NotFound();
        }

        if (Into is not null && without.Contains(Into.Name))
        {
            Preview = await Reader.PreviewPickAsync(DiskPath, commit, Into, ct);
        }

        return Page();
    }
}
