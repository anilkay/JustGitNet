using JustGitNet.Access;
using JustGitNet.Accounts;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JustGitNet.Pages;

public sealed class IndexModel(AccessService access) : PageModel
{
    public IReadOnlyList<RepoAccess> Repos { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct) => Repos = await access.ListAsync(HttpContext.CurrentUser(), ct);

    public static string LevelName(RepoLevel level) => level switch
    {
        RepoLevel.Read => "Okuma",
        RepoLevel.Write => "Yazma",
        _ => "Tam yetki",
    };
}
