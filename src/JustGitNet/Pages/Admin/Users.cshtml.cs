using JustGitNet.Accounts;
using JustGitNet.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Pages.Admin;

/// <summary>Only admins get here; Program.cs protects the whole folder.</summary>
public sealed class UsersModel(AccountService accounts, AppDbContext db) : PageModel
{
    public IReadOnlyList<User> Users { get; private set; } = [];

    public string? Error { get; private set; }

    /// <summary>What was typed into the form that failed. The password is not sent back.</summary>
    public string? Username { get; private set; }

    public async Task OnGetAsync(CancellationToken ct) => await LoadAsync(ct);

    public async Task<IActionResult> OnPostCreateAsync(string? username, string? password, bool isAdmin, CancellationToken ct)
    {
        Username = username;
        return await AnswerAsync(await accounts.CreateAsync(username?.Trim() ?? "", password ?? "", isAdmin), ct);
    }

    public async Task<IActionResult> OnPostResetPasswordAsync(int userId, string? password, CancellationToken ct)
    {
        var result = await accounts.ResetPasswordAsync(userId, password ?? "");
        if (result.Status == OpStatus.Ok && userId == HttpContext.CurrentUser().Id)
        {
            // The change ended every session of this user, this one included.
            await Session.SignInAsync(HttpContext, await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId, ct));
        }

        return await AnswerAsync(result, ct);
    }

    public async Task<IActionResult> OnPostSetAdminAsync(int userId, bool? value, CancellationToken ct) =>
        value is { } isAdmin ? await AnswerAsync(await accounts.SetAdminAsync(userId, isAdmin), ct) : BadRequest();

    public async Task<IActionResult> OnPostSetActiveAsync(int userId, bool? value, CancellationToken ct) =>
        value is { } isActive ? await AnswerAsync(await accounts.SetActiveAsync(userId, isActive), ct) : BadRequest();

    private async Task<IActionResult> AnswerAsync(OpResult result, CancellationToken ct)
    {
        if (result.Status == OpStatus.Ok)
        {
            return Redirect("/admin/users");
        }

        if (result.Status == OpStatus.NotFound)
        {
            return NotFound();
        }

        Error = result.Message;
        await LoadAsync(ct);
        return Page();
    }

    private async Task LoadAsync(CancellationToken ct) =>
        Users = await db.Users.AsNoTracking().OrderByDescending(u => u.IsActive).ThenBy(u => u.Username).ToListAsync(ct);
}
