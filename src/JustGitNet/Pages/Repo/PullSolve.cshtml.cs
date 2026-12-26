using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

/// <summary>The conflicts of a pull request, with a choice for each.</summary>
public sealed class PullSolveModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, PullService pulls, ConflictSolver solver)
    : RepoPageModel(access, repos, reader, options)
{
    /// <summary>So many of the lines around a conflict are shown.</summary>
    private const int Around = 3;

    public PullRequest Pull { get; private set; } = null!;

    public BranchInfo Source { get; private set; } = null!;

    public BranchInfo Target { get; private set; } = null!;

    /// <summary>Null if they cannot be solved on a page, or there are none any more.</summary>
    public IReadOnlyList<ConflictFile>? Files { get; private set; }

    /// <summary>What the user had chosen when something went wrong, by the number of the conflict.</summary>
    public IReadOnlyList<ConflictPick> Picks { get; private set; } = [];

    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync(string owner, string repo, int number, CancellationToken ct)
    {
        if (await FindAsync(owner, repo, number, ct) is { } refusal)
        {
            return refusal;
        }

        Files = await solver.FindAsync(DiskPath, Target.Tip, Source.Tip, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string owner, string repo, int number, string? head, string? into, CancellationToken ct)
    {
        if (await FindAsync(owner, repo, number, ct) is { } refusal)
        {
            return refusal;
        }

        var form = await Request.ReadFormAsync(ct);
        Picks = [.. Enumerable.Range(0, ConflictSolver.MaxConflicts).TakeWhile(i => form.ContainsKey($"own{i}")).Select(i => new ConflictPick(form[$"pick{i}"].ToString(), LineFixer.FromForm(form[$"own{i}"])))];
        var result = await pulls.SolveAsync(HttpContext.CurrentUser(), Access, DiskPath, Pull, Source, Target, head, into, Picks);
        switch (result.Status)
        {
            case OpStatus.Ok:
                return Redirect($"{Path}/pulls/{number}");
            case OpStatus.Invalid:
                Error = result.Message;
                Files = await solver.FindAsync(DiskPath, Target.Tip, Source.Tip, ct);
                if (head != Source.Tip || into != Target.Tip)
                {
                    Picks = []; // The numbers may stand for other conflicts now.
                }

                return Page();
            default:
                return StatusCode(StatusCodes.Status403Forbidden);
        }
    }

    /// <summary>One side between the lines around it.</summary>
    public static IReadOnlyList<DiffLine> Show(ConflictFile file, int index, string side, DiffLineKind kind) =>
    [
        .. LinesOf(file.Plain[index]).TakeLast(Around).Select(text => new DiffLine(DiffLineKind.Context, null, null, text)),
        .. LinesOf(side).Select(text => new DiffLine(kind, null, null, text)),
        .. LinesOf(file.Plain[index + 1]).Take(Around).Select(text => new DiffLine(DiffLineKind.Context, null, null, text)),
    ];

    public static IEnumerable<string> LinesOf(string bytes) => TreeEditor.Split(TreeEditor.ToText(bytes)).Select(line => line.TrimEnd('\n').TrimEnd('\r'));

    /// <summary>Null if it may be solved by this user. Then the pull request and both branches are there.</summary>
    private async Task<IActionResult?> FindAsync(string owner, string repo, int number, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct) || await pulls.FindAsync(Access.Repo.Id, number, ct) is not { State: PullState.Open } pull
            || Branches.FirstOrDefault(b => b.Name == pull.Source) is not { } source || Branches.FirstOrDefault(b => b.Name == pull.Target) is not { } target)
        {
            return NotFound();
        }

        (Pull, Source, Target) = (pull, source, target);
        return (await pulls.RightsAsync(HttpContext.CurrentUser(), Access, pull, source, ct)).CanFix ? null : StatusCode(StatusCodes.Status403Forbidden);
    }
}
