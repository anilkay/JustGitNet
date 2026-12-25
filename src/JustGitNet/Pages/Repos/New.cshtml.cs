using JustGitNet.Accounts;
using JustGitNet.Outside;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JustGitNet.Pages.Repos;

public sealed class NewModel(RepoService repos, ImportService imports) : PageModel
{
    [BindProperty]
    public string? Name { get; set; }

    /// <summary>Where the content comes from, if the repository shall not begin empty.</summary>
    public string? Address { get; private set; }

    public string? Description { get; private set; }

    public string? Error { get; private set; }

    public async Task<IActionResult> OnPostAsync(string? description, string? address, string? username, string? token)
    {
        var user = HttpContext.CurrentUser();
        var name = Name?.Trim() ?? "";
        (Address, Description) = (address, description);
        var (result, repo) = string.IsNullOrWhiteSpace(address)
            ? await repos.CreateAsync(user, name)
            : await imports.CreateAsync(user, name, address, username, token);
        if (repo is not null && !string.IsNullOrWhiteSpace(description))
        {
            // The field takes no more than the service does, so this only fails for a request that was made by hand.
            await repos.DescribeAsync(user, repo.Id, name, description.Trim());
        }

        if (repo is null)
        {
            Error = result.Message;
            return Page();
        }

        return Redirect($"/{user.Username}/{repo.Name}");
    }
}
