using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using JustGitNet.Web;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class PullModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, PullService pulls, CheckService checks, WaitingService waiting)
    : RepoPageModel(access, repos, reader, options)
{
    private const int MaxCommits = 100;

    private readonly AccessService _access = access;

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

    /// <summary>The commit this user said something about last, if the source has moved on since.</summary>
    public string? LastLook { get; private set; }

    /// <summary>Those of the commits that came after it.</summary>
    public IReadOnlySet<string> NewCommits { get; private set; } = new HashSet<string>();

    /// <summary>What other programs found out about the commits.</summary>
    public ILookup<string, CommitCheck> Checks { get; private set; } = Array.Empty<CommitCheck>().ToLookup(_ => "");

    /// <summary>The same of the last commit.</summary>
    public IReadOnlyList<CommitCheck> LastChecks { get; private set; } = [];

    public IReadOnlyList<PullReview> Reviews { get; private set; } = [];

    public bool CanMerge { get; private set; }

    public bool CanDeleteSource { get; private set; }

    /// <summary>Whether this user may make a commit of what a comment proposes.</summary>
    public bool CanFix { get; private set; }

    /// <summary>Who may read the repository, and so can be called here.</summary>
    public IReadOnlyList<User> People { get; private set; } = [];

    /// <summary>Those who were asked to review it.</summary>
    public IReadOnlyList<User> Asked => [.. Pull.Calls.Where(call => call.IsReviewer).Select(call => call.User)];

    public IReadOnlyList<string> AskedNames => [.. Asked.Select(user => user.Username)];

    /// <summary>What the rule of the target asks for.</summary>
    public PullDemand? Demand { get; private set; }

    public bool CanManage => PullService.CanManage(HttpContext.CurrentUser(), Access, Pull);

    public bool CanReview => Pull.State == PullState.Open && Source is not null && Pull.AuthorId != HttpContext.CurrentUser().Id;

    public bool CanDelete(PullEvent entry) => PullService.CanDelete(HttpContext.CurrentUser(), Access, entry);

    public string? Error { get; private set; }

    /// <summary>What the user had typed when something went wrong.</summary>
    public string Typed { get; private set; } = "";

    public IReadOnlyList<FileDiff> Files => (Preview?.Diff ?? Diff)?.Files ?? [];

    /// <summary>What was said about single lines.</summary>
    public LineTalk Lines { get; private set; } = null!;

    /// <summary>The line that a form for a comment is open at, and what is in it.</summary>
    public LinePlace? Writing { get; private set; }

    public string LineTyped { get; private set; } = "";

    public bool CanWriteOnLines => Preview is not null && PullService.CanTalk(Access);

    public bool CanTalk => PullService.CanTalk(Access);

    public bool CanFinish(PullEvent root) => PullService.CanFinish(HttpContext.CurrentUser(), Access, Pull, root);

    /// <summary>Links lead to other sites or into this one, and pictures from elsewhere are links, as in a README.</summary>
    public string Format(string text) => Markdown.ToHtml(text, LinkFrom, _ => null, name => People.Any(user => user.Username == name), _budget);

    private readonly MarkdownBudget _budget = new();

    private static string? LinkFrom(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? address : null;

    /// <param name="at">The line to write a comment on, as LineTalk.Address has it.</param>
    public async Task<IActionResult> OnGetAsync(string owner, string repo, int number, string? at, CancellationToken ct)
    {
        if (!await FindAsync(owner, repo, number, ct))
        {
            return NotFound();
        }

        var page = await ShowAsync(ct);
        await waiting.LookAsync(HttpContext.CurrentUser(), Pull, ct);
        Writing = CanWriteOnLines ? LineTalk.FindAddress(Files, at) : null;
        return page;
    }

    public async Task<IActionResult> OnPostSayOnLineAsync(
        string owner, string repo, int number, string? path, string? side, int line, string? text, string? head, string? into, CancellationToken ct)
    {
        var id = 0;
        bool? isOld = side switch { "old" => true, "new" => false, _ => null };
        var page = await ChangeAsync(owner, repo, number, ct, async () =>
        {
            var preview = Pull.State == PullState.Open && Source is not null && Target is not null
                ? await Reader.PreviewMergeAsync(DiskPath, Source, Target, ct)
                : null;
            (var result, id) = await pulls.SayOnLineAsync(
                HttpContext.CurrentUser(), Access, Pull, preview?.Diff.Files ?? [], Source, hasMoved: head != Source?.Tip || into != Target?.Tip, path, isOld, line, text);
            return result;
        }, () => $"#s{id}");

        if (Error is not null)
        {
            // The form opens again where it was, if that place is still there.
            var file = Files.ToList().FindIndex(f => f.Path == path);
            Writing = CanWriteOnLines && file >= 0 && isOld is { } old && LineTalk.FindLine(Files[file], old, line) is { } index ? new LinePlace(file, index) : null;
            (LineTyped, Typed) = Writing is null ? ("", text ?? "") : (text ?? "", "");
        }

        return page;
    }

    public Task<IActionResult> OnPostReplyAsync(string owner, string repo, int number, int id, string? text, string? back, CancellationToken ct)
    {
        Typed = text ?? "";
        return ChangeAsync(owner, repo, number, ct, () => pulls.AnswerAsync(HttpContext.CurrentUser(), Access, Pull, id, text), () => AnchorOf(id, back));
    }

    public Task<IActionResult> OnPostDoneAsync(string owner, string repo, int number, int id, bool value, string? back, CancellationToken ct) =>
        ChangeAsync(owner, repo, number, ct, () => pulls.FinishAsync(HttpContext.CurrentUser(), Access, Pull, id, value), () => AnchorOf(id, back));

    public Task<IActionResult> OnPostFixAsync(string owner, string repo, int number, int id, CancellationToken ct) =>
        ChangeAsync(owner, repo, number, ct, () => pulls.FixAsync(HttpContext.CurrentUser(), Access, DiskPath, Pull, Source, id), () => AnchorOf(id, "talk"));

    /// <summary>Back to the line, or to the place in the talk.</summary>
    private static string AnchorOf(int id, string? back) => $"#{(back == "line" ? 's' : 'y')}{id}";

    public Task<IActionResult> OnPostSayAsync(string owner, string repo, int number, PullEventKind kind, string? text, string? head, CancellationToken ct)
    {
        Typed = text ?? "";
        return ChangeAsync(owner, repo, number, ct, () => pulls.SayAsync(HttpContext.CurrentUser(), Access, Pull, kind, text, Source, head));
    }

    public Task<IActionResult> OnPostDeleteCommentAsync(string owner, string repo, int number, int id, CancellationToken ct) =>
        ChangeAsync(owner, repo, number, ct, () => pulls.DeleteCommentAsync(HttpContext.CurrentUser(), Access, Pull, id));

    public Task<IActionResult> OnPostEditAsync(string owner, string repo, int number, string? title, string? description, CancellationToken ct) =>
        ChangeAsync(owner, repo, number, ct, () => pulls.EditAsync(HttpContext.CurrentUser(), Access, Pull, title, description));

    public Task<IActionResult> OnPostAskAsync(string owner, string repo, int number, string[] reviewer, CancellationToken ct) =>
        ChangeAsync(owner, repo, number, ct, () => pulls.AskAsync(HttpContext.CurrentUser(), Access, Pull, reviewer));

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

    private async Task<IActionResult> ChangeAsync(string owner, string repo, int number, CancellationToken ct, Func<Task<OpResult>> change, Func<string>? anchor = null)
    {
        if (!await FindAsync(owner, repo, number, ct))
        {
            return NotFound();
        }

        var result = await change();
        switch (result.Status)
        {
            case OpStatus.Ok:
                return Redirect($"{Path}/pulls/{number}{anchor?.Invoke()}");
            case OpStatus.Invalid:
                Error = result.Message;
                return await FindAsync(owner, repo, number, ct) ? await ShowAsync(ct) : NotFound();
            case OpStatus.Forbidden:
                return StatusCode(StatusCodes.Status403Forbidden);
            default:
                return NotFound();
        }
    }

    private async Task LookBackAsync(BranchInfo source, BranchInfo target, CancellationToken ct)
    {
        var user = HttpContext.CurrentUser();
        if (user.Id != Pull.AuthorId
            && Pull.Events.LastOrDefault(e => e.UserId == user.Id && e.Agent is null && e.CommitId is not null)?.CommitId is { } last && last != source.Tip
            && await Reader.ListNewAsync(DiskPath, last, source, target, MaxCommits, ct) is var (commits, _))
        {
            (LastLook, NewCommits) = (last, commits.Select(c => c.Id).ToHashSet());
        }
    }

    private async Task<IActionResult> ShowAsync(CancellationToken ct)
    {
        People = await _access.ListReadersAsync(Access.Repo, ct);
        Reviews = PullService.ReviewsOf(Pull, Pull.State == PullState.Open ? Source?.Tip : Pull.HeadId);
        if (Pull.State == PullState.Open)
        {
            if (Source is not null && Target is not null)
            {
                Preview = await Reader.PreviewMergeAsync(DiskPath, Source, Target, ct);
                (Commits, HasMoreCommits) = await Reader.ListBetweenAsync(DiskPath, Source.Tip, Target.Tip, MaxCommits, ct);
                HasCommitPages = true;
                await LookBackAsync(Source, Target, ct);
                (CanMerge, CanDeleteSource, CanFix, Demand) = await pulls.RightsAsync(HttpContext.CurrentUser(), Access, Pull, Source, ct);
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

        var last = Pull.State == PullState.Open ? Source?.Tip : Pull.HeadId;
        Checks = await checks.ListAsync(Access.Repo.Id, [.. Commits.Select(c => c.Id), .. last is null ? Array.Empty<string>() : [last]], ct);
        LastChecks = [.. Checks[last ?? ""]];
        Lines = LineTalk.Of(Pull, Files);
        return Page();
    }
}
