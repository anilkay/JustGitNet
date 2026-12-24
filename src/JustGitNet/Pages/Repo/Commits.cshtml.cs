using System.Globalization;
using JustGitNet.Access;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class CommitsModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options)
    : RepoPageModel(access, repos, reader, options)
{
    /// <summary>The branch shown, or null while the repository is empty.</summary>
    public BranchInfo? Branch { get; private set; }

    public CommitPage Commits { get; private set; } = new([], HasNext: false, []);

    /// <summary>The names of the tags on each commit.</summary>
    public ILookup<string, string> Tags { get; private set; } = Array.Empty<TagInfo>().ToLookup(_ => "", _ => "");

    public int PageNumber { get; private set; } = 1;

    public async Task<IActionResult> OnGetAsync(string owner, string repo, string? branch, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct))
        {
            return NotFound();
        }

        // Only a branch from the list is accepted, so the text from the address never reaches git.
        Branch = string.IsNullOrEmpty(branch) ? Branches.FirstOrDefault() : Branches.FirstOrDefault(b => b.Name == branch);
        if (Branch is null)
        {
            return string.IsNullOrEmpty(branch) ? Page() : NotFound();
        }

        // Read by hand: in Razor Pages "page" as a parameter means the page's own route.
        if (int.TryParse(Request.Query["page"], NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 1)
        {
            PageNumber = number;
        }

        Commits = await Reader.ListCommitsAsync(DiskPath, Branch.Tip, PageNumber, ct: ct);
        Tags = (await Reader.ListTagsAsync(DiskPath, ct)).Tags.Where(tag => tag.Commit is not null).ToLookup(tag => tag.Commit!, tag => tag.Name);
        return Page();
    }

    public string LinkTo(int page)
    {
        var link = $"{Path}?branch={Uri.EscapeDataString(Branch!.Name)}";
        return page > 1 ? string.Create(CultureInfo.InvariantCulture, $"{link}&page={page}") : link;
    }
}
