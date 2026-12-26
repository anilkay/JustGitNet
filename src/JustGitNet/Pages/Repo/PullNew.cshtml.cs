using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class PullNewModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, PullService pulls)
    : BranchPairModel(access, repos, reader, options)
{
    private readonly AccessService _access = access;

    /// <summary>Null when there is nothing to compare: too few branches, or the same one twice.</summary>
    public MergePreview? Preview { get; private set; }

    /// <summary>The number of the one that is already open for these branches.</summary>
    public int? OpenPull { get; private set; }

    // Not "Title": the layout has its own.
    public string PullTitle { get; private set; } = "";

    public string Description { get; private set; } = "";

    public string? Error { get; private set; }

    /// <summary>Who can be asked to review it.</summary>
    public IReadOnlyList<User> People { get; private set; } = [];

    public IReadOnlyList<string> Reviewers { get; private set; } = [];

    public int AuthorId => HttpContext.CurrentUser().Id;

    public async Task<IActionResult> OnGetAsync(string owner, string repo, string? branch, string? into, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct) || !Choose(branch, into))
        {
            return NotFound();
        }

        if (!PullService.CanTalk(Access))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (Branch is not null && Into is not null && Branch != Into)
        {
            // What the only commit says is what the pull request is about; of several, the branch's name is the best guess.
            var (commits, _) = await Reader.ListBetweenAsync(DiskPath, Branch.Tip, Into.Tip, limit: 2, ct);
            PullTitle = commits is [{ Subject.Length: > 0 } only] ? only.Subject : Branch.Name;
        }

        return await ShowAsync(ct);
    }

    public async Task<IActionResult> OnPostAsync(
        string owner, string repo, string? branch, string? into, string? title, string? description, string[] reviewer, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct) || !Choose(branch, into) || Branch is null || Into is null)
        {
            return NotFound();
        }

        var (result, number) = await pulls.OpenAsync(HttpContext.CurrentUser(), Access, DiskPath, Branch, Into, title, description, ct, reviewers: reviewer);
        switch (result.Status)
        {
            case OpStatus.Ok:
                return Redirect($"{Path}/pulls/{number}");
            case OpStatus.Invalid:
                (Error, PullTitle, Description, Reviewers) = (result.Message, title ?? "", description ?? "", reviewer);
                return await ShowAsync(ct);
            default:
                return StatusCode(StatusCodes.Status403Forbidden);
        }
    }

    private async Task<IActionResult> ShowAsync(CancellationToken ct)
    {
        People = await _access.ListReadersAsync(Access.Repo, ct);
        if (Branch is not null && Into is not null && Branch != Into)
        {
            OpenPull = await pulls.FindOpenAsync(Access.Repo.Id, Branch.Name, Into.Name, ct);
            Preview = await Reader.PreviewMergeAsync(DiskPath, Branch, Into, ct);
        }

        return Page();
    }
}
