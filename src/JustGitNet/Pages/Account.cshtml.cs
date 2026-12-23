using JustGitNet.Accounts;
using JustGitNet.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Pages;

public sealed class AccountModel(AccountService accounts, AppDbContext db) : PageModel
{
    [BindProperty]
    public string? Current { get; set; }

    [BindProperty]
    public string? Next { get; set; }

    [BindProperty]
    public string? Confirm { get; set; }

    [TempData]
    public bool Changed { get; set; }

    public string? Error { get; private set; }

    public async Task<IActionResult> OnPostAsync()
    {
        if (Next != Confirm)
        {
            Error = "Yeni şifreler aynı değil.";
            return Page();
        }

        var id = HttpContext.CurrentUser().Id;
        var result = await accounts.ChangePasswordAsync(id, Current ?? "", Next ?? "");
        if (result.Status != OpStatus.Ok)
        {
            Error = result.Message;
            return Page();
        }

        // The change ended every session, this one included, so it gets a new cookie.
        await Session.SignInAsync(HttpContext, await db.Users.AsNoTracking().SingleAsync(u => u.Id == id));
        Changed = true;
        return RedirectToPage();
    }
}
