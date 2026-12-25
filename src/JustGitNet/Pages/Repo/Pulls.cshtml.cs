using System.Globalization;
using JustGitNet.Access;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class PullsModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, PullService pulls)
    : RepoPageModel(access, repos, reader, options)
{
    /// <summary>The lists, with the names their addresses use.</summary>
    public static readonly IReadOnlyList<(PullState State, string Address, string Name)> Lists =
        [(PullState.Open, "open", "Açık"), (PullState.Merged, "merged", "Merge edilmiş"), (PullState.Closed, "closed", "Kapatılmış")];

    public PullState State { get; private set; } = PullState.Open;

    public IReadOnlyList<PullSummary> Items { get; private set; } = [];

    public int PageNumber { get; private set; } = 1;

    public bool HasNext { get; private set; }

    public string LinkToList(PullState state, int page = 1) =>
        $"{Path}/pulls?state={Lists.First(list => list.State == state).Address}{(page > 1 ? $"&page={page}" : "")}";

    public async Task<IActionResult> OnGetAsync(string owner, string repo, string? state, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct))
        {
            return NotFound();
        }

        State = Lists.FirstOrDefault(list => list.Address == state) is { Name: not null } list ? list.State : PullState.Open;
        if (int.TryParse(Request.Query["page"], NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 1)
        {
            PageNumber = number;
        }

        (Items, HasNext) = await pulls.ListAsync(Access.Repo.Id, State, PageNumber, ct);
        return Page();
    }
}
