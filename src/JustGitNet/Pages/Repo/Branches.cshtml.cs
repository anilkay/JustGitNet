using JustGitNet.Access;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class BranchesModel(
    AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, AppDbContext db)
    : RepoPageModel(access, repos, reader, options)
{
    private List<BranchRule> _rules = [];

    public bool HasRule(string branch) => BranchPattern.FindBest(_rules, branch) is not null;

    public async Task<IActionResult> OnGetAsync(string owner, string repo, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct))
        {
            return NotFound();
        }

        _rules = await db.BranchRules.AsNoTracking().Where(r => r.RepositoryId == Access.Repo.Id).ToListAsync(ct);
        return Page();
    }
}
