using System.Globalization;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Outside;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class SettingsModel(
    AccessService access,
    RepoService repos,
    GitReader reader,
    IOptions<AppOptions> options,
    PermissionService permissions,
    WebhookService webhooks,
    MirrorService mirrors,
    AppDbContext db)
    : RepoPageModel(access, repos, reader, options)
{
    private readonly RepoService _repos = repos;
    private readonly AppOptions _options = options.Value;

    /// <summary>What was typed, or what is stored.</summary>
    public string NewName { get; private set; } = "";

    public string Description { get; private set; } = "";

    public IReadOnlyList<Webhook> Webhooks { get; private set; } = [];

    /// <summary>Shown once, right after the webhook was added.</summary>
    public string? NewSecret { get; private set; }

    public string? WebhookUrl { get; private set; }

    public Mirror? Mirror { get; private set; }

    public string? MirrorUrl { get; private set; }

    public string? MirrorUsername { get; private set; }

    public SyncDirection? MirrorDirection { get; private set; }

    public IReadOnlyList<RepositoryAccess> Grants { get; private set; } = [];

    public IReadOnlyList<BranchRule> Rules { get; private set; } = [];

    /// <summary>The names of the checks that have come in here lately.</summary>
    public IReadOnlyList<string> KnownChecks { get; private set; } = [];

    /// <summary>Force permission is shown to everyone here, but only an admin gets the buttons.</summary>
    public bool IsAdmin => HttpContext.CurrentUser().IsAdmin;

    public string? Error { get; private set; }

    /// <summary>What was typed into the form that failed, so that it need not be typed again.</summary>
    public string? Username { get; private set; }

    public string? Pattern { get; private set; }

    public IEnumerable<User> UsersWithWriteAccess =>
        Grants.Where(grant => grant.Level == AccessLevel.Write).Select(grant => grant.User);

    /// <summary>Usually a rule made in advance, but it also reveals a typo.</summary>
    public bool IsForMissingBranch(BranchRule rule) =>
        !rule.Pattern.EndsWith('*') && !Branches.Any(b => b.Name.Equals(rule.Pattern, StringComparison.OrdinalIgnoreCase));

    public async Task<IActionResult> OnGetAsync(string owner, string repo, CancellationToken ct) =>
        await RefuseAsync(owner, repo, ct) ?? await ShowAsync(ct);

    public async Task<IActionResult> OnPostDescribeAsync(string owner, string repo, string? name, string? description, CancellationToken ct)
    {
        if (await RefuseAsync(owner, repo, ct) is { } refusal)
        {
            return refusal;
        }

        (NewName, Description) = (name?.Trim() ?? "", description?.Trim() ?? "");
        var result = await _repos.DescribeAsync(HttpContext.CurrentUser(), Access.Repo.Id, NewName, Description);
        return await AnswerAsync(result, $"/{Access.Repo.Owner.Username}/{NewName}/settings#general", ct);
    }

    public Task<IActionResult> OnPostArchiveAsync(string owner, string repo, bool? value, CancellationToken ct) =>
        ChangeAsync(owner, repo, ct, "archive", value is not { } archived ? null : (user, id) => _repos.SetArchivedAsync(user, id, archived));

    public Task<IActionResult> OnPostSetAccessAsync(string owner, string repo, string? username, AccessLevel? level, CancellationToken ct)
    {
        Username = username;
        return ChangeAsync(owner, repo, ct, "access", level is null
            ? null
            : (user, id) => permissions.SetAccessAsync(user, id, username?.Trim() ?? "", level));
    }

    public Task<IActionResult> OnPostRemoveAccessAsync(string owner, string repo, string? username, CancellationToken ct) =>
        ChangeAsync(owner, repo, ct, "access", (user, id) => permissions.SetAccessAsync(user, id, username ?? "", level: null));

    public Task<IActionResult> OnPostSetForceAsync(string owner, string repo, int userId, bool? value, CancellationToken ct) =>
        ChangeAsync(owner, repo, ct, "access", value is not { } force
            ? null
            : (user, id) => permissions.SetForceAsync(user, id, userId, force));

    public Task<IActionResult> OnPostAddRuleAsync(string owner, string repo, string? pattern, CancellationToken ct)
    {
        Pattern = pattern;
        return ChangeAsync(owner, repo, ct, "rules", (user, id) => permissions.AddRuleAsync(user, id, pattern?.Trim() ?? ""));
    }

    public Task<IActionResult> OnPostRemoveRuleAsync(string owner, string repo, int ruleId, CancellationToken ct) =>
        ChangeAsync(owner, repo, ct, "rules", (user, id) => permissions.RemoveRuleAsync(user, id, ruleId));

    public Task<IActionResult> OnPostSetRuleUserAsync(
        string owner, string repo, int ruleId, int userId, bool? listed, CancellationToken ct) =>
        ChangeAsync(owner, repo, ct, "rules", listed is not { } value
            ? null
            : (user, id) => permissions.SetRuleUserAsync(user, id, ruleId, userId, value));

    public Task<IActionResult> OnPostSetRuleForceAsync(
        string owner, string repo, int ruleId, int userId, bool? value, CancellationToken ct) =>
        ChangeAsync(owner, repo, ct, "rules", value is not { } force
            ? null
            : (user, id) => permissions.SetRuleForceAsync(user, id, ruleId, userId, force));

    /// <param name="approvals">"push" or a number.</param>
    /// <param name="checks">An empty field arrives as null, so what is missing means none here.</param>
    public Task<IActionResult> OnPostSetRuleApprovalsAsync(string owner, string repo, int ruleId, string? approvals, string? checks, CancellationToken ct)
    {
        int? count = int.TryParse(approvals, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
        return ChangeAsync(owner, repo, ct, "rules", count is null && approvals != "push"
            ? null
            : (user, id) => permissions.SetRuleApprovalsAsync(user, id, ruleId, count, checks ?? ""));
    }

    public async Task<IActionResult> OnPostAddWebhookAsync(string owner, string repo, string? url, CancellationToken ct)
    {
        if (await RefuseAsync(owner, repo, ct) is { } refusal)
        {
            return refusal;
        }

        var (result, secret) = await webhooks.AddAsync(HttpContext.CurrentUser(), Access.Repo.Id, url);
        if (secret is null)
        {
            WebhookUrl = url;
            return await AnswerAsync(result, $"{Path}/settings#webhooks", ct);
        }

        // Shown without a redirect, so that the secret is not kept anywhere on the way.
        NewSecret = secret;
        return await ShowAsync(ct);
    }

    public Task<IActionResult> OnPostRemoveWebhookAsync(string owner, string repo, int webhookId, CancellationToken ct) =>
        ChangeAsync(owner, repo, ct, "webhooks", (user, id) => webhooks.RemoveAsync(user, id, webhookId));

    public Task<IActionResult> OnPostTryWebhookAsync(string owner, string repo, int webhookId, CancellationToken ct) =>
        ChangeAsync(owner, repo, ct, "webhooks", (user, id) => webhooks.TryAsync(user, id, webhookId, _options.AddressFor(Request)));

    public Task<IActionResult> OnPostSetMirrorAsync(string owner, string repo, string? address, string? username, string? token, string? direction, CancellationToken ct)
    {
        SyncDirection? chosen = direction switch { "both" => SyncDirection.Both, "in" => SyncDirection.In, "out" => SyncDirection.Out, _ => null };
        (MirrorUrl, MirrorUsername, MirrorDirection) = (address, username, chosen);
        return ChangeAsync(owner, repo, ct, "mirror", chosen is { } way ? (user, id) => mirrors.SetAsync(user, id, address, username, token, way) : null);
    }

    public Task<IActionResult> OnPostRemoveMirrorAsync(string owner, string repo, CancellationToken ct) =>
        ChangeAsync(owner, repo, ct, "mirror", mirrors.RemoveAsync);

    public Task<IActionResult> OnPostSyncMirrorAsync(string owner, string repo, CancellationToken ct) =>
        ChangeAsync(owner, repo, ct, "mirror", mirrors.SyncAsync);

    public async Task<IActionResult> OnPostDeleteAsync(string owner, string repo, string? confirmation, CancellationToken ct) =>
        await RefuseAsync(owner, repo, ct)
        ?? await AnswerAsync(await _repos.DeleteAsync(HttpContext.CurrentUser(), Access.Repo.Id, confirmation?.Trim() ?? ""), "/", ct);

    /// <summary>Applies a change. It is null when the form was incomplete, which no button of the page can cause.</summary>
    private async Task<IActionResult> ChangeAsync(
        string owner, string repo, CancellationToken ct, string section, Func<User, int, Task<OpResult>>? change)
    {
        if (await RefuseAsync(owner, repo, ct) is { } refusal)
        {
            return refusal;
        }

        return change is null
            ? BadRequest()
            : await AnswerAsync(await change(HttpContext.CurrentUser(), Access.Repo.Id), $"{Path}/settings#{section}", ct);
    }

    private async Task<IActionResult> AnswerAsync(OpResult result, string next, CancellationToken ct)
    {
        switch (result.Status)
        {
            case OpStatus.Ok:
                return Redirect(next);
            case OpStatus.Invalid:
                Error = result.Message;
                return await ShowAsync(ct);
            case OpStatus.Forbidden:
                return StatusCode(StatusCodes.Status403Forbidden);
            default:
                return NotFound();
        }
    }

    private async Task<IActionResult?> RefuseAsync(string owner, string repo, CancellationToken ct) =>
        !await LoadAsync(owner, repo, ct) ? NotFound()
        : Access.Level != RepoLevel.Full ? StatusCode(StatusCodes.Status403Forbidden)
        : null;

    private async Task<IActionResult> ShowAsync(CancellationToken ct)
    {
        var id = Access.Repo.Id;
        if (NewName.Length == 0)
        {
            (NewName, Description) = (Access.Repo.Name, Access.Repo.Description);
        }

        Grants = await db.RepositoryAccess.AsNoTracking()
            .Include(grant => grant.User)
            .Where(grant => grant.RepositoryId == id)
            .OrderBy(grant => grant.User.Username)
            .ToListAsync(ct);
        Rules = await db.BranchRules.AsNoTracking()
            .Include(rule => rule.Users.OrderBy(entry => entry.User.Username))
            .ThenInclude(entry => entry.User)
            .Where(rule => rule.RepositoryId == id)
            .OrderBy(rule => rule.Pattern)
            .ToListAsync(ct);
        KnownChecks = await db.CommitChecks.Where(check => check.RepositoryId == id).GroupBy(check => check.Name)
            .Select(group => new { Name = group.Key, Last = group.Max(check => check.Id) }).OrderByDescending(item => item.Last).Take(10).Select(item => item.Name).ToListAsync(ct);
        Webhooks = await webhooks.ListAsync(HttpContext.CurrentUser(), id, ct);
        Mirror = await mirrors.FindAsync(id, ct);
        return Page();
    }
}
