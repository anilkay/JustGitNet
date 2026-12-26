using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

/// <summary>A form with the text of one file.</summary>
public sealed class EditModel(
    AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, FileReader files, LineFixer fixer, EditService edits)
    : PathPageModel(access, repos, reader, options, files)
{
    /// <summary>With "\n" at the end of each line; null if this file cannot be changed here.</summary>
    public string? Text { get; private set; }

    /// <summary>The commit that the text is from.</summary>
    public string Seen { get; private set; } = "";

    public string Message { get; private set; } = "";

    public string NewBranch { get; private set; } = "";

    public bool MayPush { get; private set; }

    /// <summary>Whether a new branch is chosen.</summary>
    public bool IsForPull { get; private set; }

    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync(string owner, string repo, string? path, string? branch, CancellationToken ct)
    {
        if (!await FindAsync(owner, repo, path, branch, commit: null, ct) || Entry is not { Kind: EntryKind.File })
        {
            return NotFound();
        }

        if (!EditService.CanEdit(Access))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        Seen = Branch!.Tip;
        Text = await fixer.ReadTextAsync(DiskPath, Seen, FilePath, ct);
        await PrepareAsync(ct);
        IsForPull = !MayPush;
        NewBranch = EditService.SuggestBranch(HttpContext.CurrentUser(), Branches);
        return Page();
    }

    /// <param name="head">The commit that the form's text was from.</param>
    /// <param name="way">"push" or "pull".</param>
    public async Task<IActionResult> OnPostAsync(
        string owner, string repo, string? path, string? branch, string? text, string? message, string? head, string? way, string? newBranch, CancellationToken ct)
    {
        // The file may be gone from the branch by now. What was typed is not lost because of that.
        if (!await FindAsync(owner, repo, path, branch, commit: null, ct) || Branch is null || head is null
            || await Reader.FindCommitAsync(DiskPath, head, ct) is not { } seen || seen.Info.Id != head)
        {
            return NotFound();
        }

        IsForPull = way == "pull";
        var target = IsForPull ? (newBranch ?? "").Trim() : null;
        var result = await edits.SaveAsync(HttpContext.CurrentUser(), Access, DiskPath, Branch, head, FilePath, text ?? "", message, target);
        switch (result.Status)
        {
            case OpStatus.Ok when target is not null:
                return Redirect($"{Path}/pulls/new?branch={Uri.EscapeDataString(target)}&into={Uri.EscapeDataString(Branch.Name)}");
            case OpStatus.Ok:
                return Redirect(LinkTo(FilePath));
            case OpStatus.Invalid:
                (Error, Text, Message, Seen, NewBranch) = (result.Message, LineFixer.FromForm(text), message ?? "", head, newBranch ?? "");
                await PrepareAsync(ct);
                return Page();
            default:
                return StatusCode(StatusCodes.Status403Forbidden);
        }
    }

    private async Task PrepareAsync(CancellationToken ct) => MayPush = await edits.MayPushAsync(HttpContext.CurrentUser(), Access, Branch!.Name, ct);
}
