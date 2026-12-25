using JustGitNet.Access;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

/// <summary>The names of all files, for the window that finds one while its name is typed.</summary>
public sealed class FileListModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, FileReader files)
    : PathPageModel(access, repos, reader, options, files)
{
    public async Task<IActionResult> OnGetAsync(string owner, string repo, string? branch, CancellationToken ct)
    {
        if (!await FindAsync(owner, repo, path: null, branch, commit: null, ct))
        {
            return NotFound();
        }

        var (paths, isCut) = Branch is null ? ([], false) : await Files.ListPathsAsync(DiskPath, Tip, ct);
        return new JsonResult(new { paths, isCut });
    }
}
