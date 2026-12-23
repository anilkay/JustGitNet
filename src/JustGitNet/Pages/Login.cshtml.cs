using JustGitNet.Accounts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JustGitNet.Pages;

public sealed class LoginModel(AccountService accounts, ILogger<LoginModel> logger) : PageModel
{
    [BindProperty]
    public string? Username { get; set; }

    [BindProperty]
    public string? Password { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public string? Error { get; private set; }

    public bool NeedsFirstAdmin { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (HttpContext.FindCurrentUser() is not null)
        {
            return Redirect("/");
        }

        NeedsFirstAdmin = !await accounts.AnyUserAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var result = await accounts.LoginAsync(Username ?? "", Password ?? "", ClientIp.Of(HttpContext), ct);
        if (result is { Status: LoginStatus.Success, User: { } user })
        {
            await Session.SignInAsync(HttpContext, user);
            logger.LogInformation("{Username} logged in from {Address}", user.Username, ClientIp.Of(HttpContext));
            return Redirect(Url.IsLocalUrl(ReturnUrl) ? ReturnUrl! : "/");
        }

        if (result.Status == LoginStatus.Throttled)
        {
            Response.StatusCode = StatusCodes.Status429TooManyRequests;
            Error = "Çok fazla hatalı deneme yapıldı. 15 dakika sonra yeniden deneyin.";
        }
        else
        {
            Error = "Kullanıcı adı veya şifre hatalı.";
        }

        return Page();
    }
}
