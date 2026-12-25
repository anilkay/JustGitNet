using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

/// <summary>What has happened to a pull request since somebody looked at it.</summary>
public sealed class PullSinceModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, PullService pulls)
    : RepoPageModel(access, repos, reader, options)
{
    public PullRequest Pull { get; private set; } = null!;

    /// <summary>What was said about the older commit: by this user, if there is something.</summary>
    public PullEvent Look { get; private set; } = null!;

    public bool IsMine => Look.UserId == HttpContext.CurrentUser().Id;

    public PullProgress Progress { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(string owner, string repo, int number, string commit, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct) || await pulls.FindAsync(Access.Repo.Id, number, ct) is not { } pull)
        {
            return NotFound();
        }

        // Only commits that the pull request itself knows: the address must not open any other.
        var user = HttpContext.CurrentUser();
        var looks = pull.Events.Where(e => e.CommitId == commit).ToList();
        if ((looks.LastOrDefault(e => e.UserId == user.Id && e.Agent is null) ?? looks.LastOrDefault()) is not { } look)
        {
            return NotFound();
        }

        var source = Branches.FirstOrDefault(b => b.Name == pull.Source);
        var target = Branches.FirstOrDefault(b => b.Name == pull.Target);
        if (pull.State != PullState.Open || source is null || target is null
            || await Reader.ReadProgressAsync(DiskPath, commit, source, target, ct) is not { } progress)
        {
            return Redirect($"{Path}/pulls/{number}");
        }

        (Pull, Look, Progress) = (pull, look, progress);
        return Page();
    }
}
