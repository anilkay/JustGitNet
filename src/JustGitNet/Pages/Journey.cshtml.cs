using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Learning;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JustGitNet.Pages;

public sealed class JourneyModel(Journey journey) : PageModel
{
    public IReadOnlyDictionary<Station, DateTimeOffset> Reached { get; private set; } = new Dictionary<Station, DateTimeOffset>();

    public async Task OnGetAsync(CancellationToken ct) =>
        Reached = (await journey.ListAsync(HttpContext.CurrentUser().Id, ct)).ToDictionary(visit => visit.Station, visit => visit.ReachedAt);
}
