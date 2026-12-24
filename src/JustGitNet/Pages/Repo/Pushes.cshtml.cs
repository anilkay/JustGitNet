using System.Globalization;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class PushesModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, PushLog log)
    : RepoPageModel(access, repos, reader, options)
{
    public PushPage Pushes { get; private set; } = new([], HasNext: false);

    public int PageNumber { get; private set; } = 1;

    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync(string owner, string repo, CancellationToken ct) =>
        await LoadAsync(owner, repo, ct) ? await ShowAsync(ct) : NotFound();

    public Task<IActionResult> OnPostUndoAsync(string owner, string repo, int id, CancellationToken ct) =>
        ChangeAsync(owner, repo, ct, () => log.UndoAsync(HttpContext.CurrentUser(), Access, DiskPath, id));

    public Task<IActionResult> OnPostRescueAsync(string owner, string repo, int id, CancellationToken ct) =>
        ChangeAsync(owner, repo, ct, () => log.RescueAsync(HttpContext.CurrentUser(), Access, DiskPath, id));

    /// <summary>"main branch'i", "v1 tag'i" or a full name, as the start of a sentence about it.</summary>
    public static (string Name, string Kind) Describe(string refName) =>
        refName.StartsWith("refs/heads/", StringComparison.Ordinal) ? (refName["refs/heads/".Length..], "branch")
        : refName.StartsWith("refs/tags/", StringComparison.Ordinal) ? (refName["refs/tags/".Length..], "tag")
        : (refName, "ref");

    private async Task<IActionResult> ChangeAsync(string owner, string repo, CancellationToken ct, Func<Task<OpResult>> change)
    {
        if (!await LoadAsync(owner, repo, ct))
        {
            return NotFound();
        }

        var result = await change();
        switch (result.Status)
        {
            case OpStatus.Ok:
                return Redirect($"{Path}/pushes");
            case OpStatus.Invalid:
                Error = result.Message;
                return await ShowAsync(ct);
            case OpStatus.Forbidden:
                return StatusCode(StatusCodes.Status403Forbidden);
            default:
                return NotFound();
        }
    }

    private async Task<IActionResult> ShowAsync(CancellationToken ct)
    {
        if (int.TryParse(Request.Query["page"], NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 1)
        {
            PageNumber = number;
        }

        Pushes = await log.ListAsync(HttpContext.CurrentUser(), Access, DiskPath, PageNumber, ct);
        return Page();
    }
}
