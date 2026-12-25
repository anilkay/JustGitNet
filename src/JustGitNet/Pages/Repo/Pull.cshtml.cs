using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using JustGitNet.Web;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class PullModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, PullService pulls)
    : RepoPageModel(access, repos, reader, options)
{
    private const int MaxCommits = 100;

    public PullRequest Pull { get; private set; } = null!;

    /// <summary>The branches as they are now; null if there is none of that name.</summary>
    public BranchInfo? Source { get; private set; }

    public BranchInfo? Target { get; private set; }

    /// <summary>What the merge would do. Only of an open one with both branches.</summary>
    public MergePreview? Preview { get; private set; }

    /// <summary>What it brought or would have brought, once it has ended. Null if that is no longer known.</summary>
    public CommitDiff? Diff { get; private set; }

    public DiffSides? Sides { get; private set; }

    public IReadOnlyList<CommitInfo> Commits { get; private set; } = [];

    public bool HasMoreCommits { get; private set; }

    /// <summary>Whether the commits have pages: those that no branch or tag leads to have none.</summary>
    public bool HasCommitPages { get; private set; }

    public IReadOnlyList<PullReview> Reviews { get; private set; } = [];

    public bool CanMerge { get; private set; }

    public bool CanDeleteSource { get; private set; }

    public bool CanManage => PullService.CanManage(HttpContext.CurrentUser(), Access, Pull);

    public bool CanReview => Pull.State == PullState.Open && Source is not null && Pull.AuthorId != HttpContext.CurrentUser().Id;

    public bool CanDelete(PullEvent entry) => PullService.CanDelete(HttpContext.CurrentUser(), Access, entry);

    public string? Error { get; private set; }

    /// <summary>What the user had typed when something went wrong.</summary>
    public string Typed { get; private set; } = "";

    /// <summary>Links lead to other sites or into this one, and pictures from elsewhere are links, as in a README.</summary>
    public static string Format(string text) => Markdown.ToHtml(text, LinkFrom, _ => null);

    private static string? LinkFrom(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? address : null;

    public async Task<IActionResult> OnGetAsync(string owner, string repo, int number, CancellationToken ct) =>
        await FindAsync(owner, repo, number, ct) ? await ShowAsync(ct) : NotFound();

    public Task<IActionResult> OnPostSayAsync(string owner, string repo, int number, PullEventKind kind, string? text, string? head, CancellationToken ct)
    {
        Typed = text ?? "";
        return ChangeAsync(owner, repo, number, ct, () => pulls.SayAsync(HttpContext.CurrentUser(), Access, Pull, kind, text, Source, head));
    }

    public Task<IActionResult> OnPostDeleteCommentAsync(string owner, string repo, int number, int id, CancellationToken ct) =>
        ChangeAsync(owner, repo, number, ct, () => pulls.DeleteCommentAsync(HttpContext.CurrentUser(), Access, Pull, id));

    public Task<IActionResult> OnPostEditAsync(string owner, string repo, int number, string? title, string? description, CancellationToken ct) =>
        ChangeAsync(owner, repo, number, ct, () => pulls.EditAsync(HttpContext.CurrentUser(), Access, Pull, title, description));

    public Task<IActionResult> OnPostCloseAsync(string owner, string repo, int number, CancellationToken ct) =>
        ChangeAsync(owner, repo, number, ct, () => pulls.CloseAsync(HttpContext.CurrentUser(), Access, DiskPath, Pull, Source, Target));

    public Task<IActionResult> OnPostReopenAsync(string owner, string repo, int number, CancellationToken ct) =>
        ChangeAsync(owner, repo, number, ct, () => pulls.ReopenAsync(HttpContext.CurrentUser(), Access, Pull, Source, Target));

    public Task<IActionResult> OnPostMergeAsync(string owner, string repo, int number, string? head, string? way, bool deleteSource, CancellationToken ct) =>
        ChangeAsync(owner, repo, number, ct, () =>
            pulls.MergeAsync(HttpContext.CurrentUser(), Access, DiskPath, Pull, Source, Target, head, squash: way == "squash", deleteSource));

    private async Task<bool> FindAsync(string owner, string repo, int number, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct) || await pulls.FindAsync(Access.Repo.Id, number, ct) is not { } pull)
        {
            return false;
        }

        Pull = pull;
        Source = Branches.FirstOrDefault(b => b.Name == pull.Source);
        Target = Branches.FirstOrDefault(b => b.Name == pull.Target);
        return true;
    }

    private async Task<IActionResult> ChangeAsync(string owner, string repo, int number, CancellationToken ct, Func<Task<OpResult>> change)
    {
        if (!await FindAsync(owner, repo, number, ct))
        {
            return NotFound();
        }

        var result = await change();
        switch (result.Status)
        {
            case OpStatus.Ok:
                return Redirect($"{Path}/pulls/{number}");
            case OpStatus.Invalid:
                Error = result.Message;
                return await FindAsync(owner, repo, number, ct) ? await ShowAsync(ct) : NotFound();
            case OpStatus.Forbidden:
                return StatusCode(StatusCodes.Status403Forbidden);
            default:
                return NotFound();
        }
    }

    private async Task<IActionResult> ShowAsync(CancellationToken ct)
    {
        Reviews = PullService.ReviewsOf(Pull, Pull.State == PullState.Open ? Source?.Tip : Pull.HeadId);
        if (Pull.State == PullState.Open)
        {
            if (Source is not null && Target is not null)
            {
                Preview = await Reader.PreviewMergeAsync(DiskPath, Source, Target, ct);
                (Commits, HasMoreCommits) = await Reader.ListBetweenAsync(DiskPath, Source.Tip, Target.Tip, MaxCommits, ct);
                HasCommitPages = true;
                (CanMerge, CanDeleteSource) = await pulls.RightsAsync(HttpContext.CurrentUser(), Access, Pull, Source, ct);
            }
        }
        else if (Pull is { BaseId: { } start, HeadId: { } end })
        {
            (Commits, HasMoreCommits) = await Reader.ListBetweenAsync(DiskPath, end, start, MaxCommits, ct);
            HasCommitPages = await Reader.FindCommitAsync(DiskPath, end, ct) is not null;
            if (await Reader.ReadChangesSinceAsync(DiskPath, end, start, ct) is var (parted, diff))
            {
                Diff = diff;
                Sides = HasCommitPages ? new DiffSides(Path, parted, end) : null;
            }
        }

        return Page();
    }
}
