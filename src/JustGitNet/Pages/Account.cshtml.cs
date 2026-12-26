using System.Globalization;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Learning;
using JustGitNet.Mcp;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages;

public sealed class AccountModel(
    AccountService accounts, AccessTokenService tokens, AccessService access, AppDbContext db, Journey journey, IOptions<AppOptions> options) : PageModel
{
    public string McpUrl => options.Value.AddressFor(Request) + McpEndpoints.Path;

    public string SkillUrl => options.Value.AddressFor(Request) + McpEndpoints.SkillPath;

    [BindProperty]
    public string? Current { get; set; }

    [BindProperty]
    public string? Next { get; set; }

    [BindProperty]
    public string? Confirm { get; set; }

    [TempData]
    public bool Changed { get; set; }

    public string? Error { get; private set; }

    public IReadOnlyList<AccessToken> Tokens { get; private set; } = [];

    public IReadOnlyList<Repository> Repos { get; private set; } = [];

    /// <summary>Present only in the answer to its creation.</summary>
    public string? NewToken { get; private set; }

    public string? TokenName { get; private set; }

    public string? TokenRepo { get; private set; }

    public string? ChosenRights { get; private set; }

    public string? TokenError { get; private set; }

    public Task OnGetAsync() => LoadAsync();

    public async Task<IActionResult> OnPostAsync()
    {
        if (Next != Confirm)
        {
            Error = "Yeni şifreler aynı değil.";
            return await ShowAsync();
        }

        var id = HttpContext.CurrentUser().Id;
        var result = await accounts.ChangePasswordAsync(id, Current ?? "", Next ?? "");
        if (result.Status != OpStatus.Ok)
        {
            Error = result.Message;
            return await ShowAsync();
        }

        // The change ended every session, this one included, so it gets a new cookie.
        await Session.SignInAsync(HttpContext, await db.Users.AsNoTracking().SingleAsync(u => u.Id == id));
        Changed = true;
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostCreateTokenAsync(string? name, string? repo, string? rights)
    {
        // A value that is no number becomes a repository that does not exist, never "all repositories".
        int? repoId = string.IsNullOrEmpty(repo) ? null : int.TryParse(repo, CultureInfo.InvariantCulture, out var id) ? id : 0;

        // Likewise, a value that the page does not offer gives the lesser right.
        var (result, token) = await tokens.CreateAsync(HttpContext.CurrentUser(), name ?? "", repoId, rights switch
        {
            null or "write" => TokenRights.Write,
            "agent" => TokenRights.Agent,
            "comment" => TokenRights.Comment,
            _ => TokenRights.Read,
        });
        TokenError = result.Message;
        TokenName = name;
        TokenRepo = repo;
        ChosenRights = rights;

        // Shown without a redirect, so that the token is not kept anywhere on the way.
        NewToken = token;
        if (token is not null)
        {
            await journey.ReachAsync(HttpContext.CurrentUser(), Station.Token);
        }

        return await ShowAsync();
    }

    public async Task<IActionResult> OnPostRevokeTokenAsync(int id)
    {
        await tokens.RevokeAsync(HttpContext.CurrentUser().Id, id);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSetJourneyAsync(bool? on)
    {
        if (on is { } choice)
        {
            await journey.TurnAsync(HttpContext.CurrentUser().Id, choice);
        }

        return RedirectToPage(null, null, null, "journey");
    }

    private async Task LoadAsync()
    {
        var user = HttpContext.CurrentUser();
        Tokens = await tokens.ListAsync(user.Id, HttpContext.RequestAborted);
        Repos = [.. (await access.ListAsync(user, HttpContext.RequestAborted)).Select(a => a.Repo)];
    }

    private async Task<PageResult> ShowAsync()
    {
        await LoadAsync();
        return Page();
    }
}
