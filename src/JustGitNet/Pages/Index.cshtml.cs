using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Learning;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JustGitNet.Pages;

public sealed class IndexModel(AccessService access, Journey journey) : PageModel
{
    public IReadOnlyList<RepoAccess> Repos { get; private set; } = [];

    public IReadOnlySet<Station> Reached { get; private set; } = new HashSet<Station>();

    public async Task OnGetAsync(CancellationToken ct)
    {
        var user = HttpContext.CurrentUser();
        Repos = await access.ListAsync(user, ct);
        Reached = (await journey.ListAsync(user.Id, ct)).Select(visit => visit.Station).ToHashSet();
    }

    public static string LevelName(RepoLevel level) => level switch
    {
        RepoLevel.Read => "Okuma",
        RepoLevel.Write => "Yazma",
        _ => "Tam yetki",
    };
}
