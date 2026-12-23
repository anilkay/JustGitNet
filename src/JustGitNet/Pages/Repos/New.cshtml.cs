using JustGitNet.Accounts;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JustGitNet.Pages.Repos;

public sealed class NewModel(RepoService repos) : PageModel
{
    [BindProperty]
    public string? Name { get; set; }

    public string? Error { get; private set; }

    public async Task<IActionResult> OnPostAsync()
    {
        var user = HttpContext.CurrentUser();
        var (result, repo) = await repos.CreateAsync(user, Name?.Trim() ?? "");
        if (repo is null)
        {
            Error = result.Message;
            return Page();
        }

        return Redirect($"/{user.Username}/{repo.Name}");
    }
}
