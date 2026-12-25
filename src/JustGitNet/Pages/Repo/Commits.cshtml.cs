using System.Globalization;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Outside;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class CommitsModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, ImportService imports, CheckService checks)
    : RepoPageModel(access, repos, reader, options)
{
    /// <summary>The branch shown, or null while the repository is empty.</summary>
    public BranchInfo? Branch { get; private set; }

    public CommitPage Commits { get; private set; } = new([], HasNext: false, []);

    /// <summary>The names of the tags on each commit.</summary>
    public ILookup<string, string> Tags { get; private set; } = Array.Empty<TagInfo>().ToLookup(_ => "", _ => "");

    /// <summary>What other programs found out about each commit.</summary>
    public ILookup<string, CommitCheck> Checks { get; private set; } = Array.Empty<CommitCheck>().ToLookup(_ => "");

    public int PageNumber { get; private set; } = 1;

    /// <summary>Only looked up for an empty repository.</summary>
    public RepoImport? Import { get; private set; }

    public string? Error { get; private set; }

    public string? Address { get; private set; }

    /// <summary>For the form that an empty repository has.</summary>
    public async Task<IActionResult> OnPostImportAsync(string owner, string repo, string? address, string? username, string? token, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct))
        {
            return NotFound();
        }

        var result = await imports.StartAsync(HttpContext.CurrentUser(), Access.Repo.Id, address, username, token);
        if (result.Status == OpStatus.Invalid && Branches.Count == 0)
        {
            (Error, Address) = (result.Message, address);
            Import = await imports.FindAsync(Access.Repo.Id, ct);
            return Page();
        }

        return result.Status switch
        {
            OpStatus.Forbidden => StatusCode(StatusCodes.Status403Forbidden),
            OpStatus.NotFound => NotFound(),
            _ => Redirect(Path),
        };
    }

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
            Import = await imports.FindAsync(Access.Repo.Id, ct);
            return string.IsNullOrEmpty(branch) ? Page() : NotFound();
        }

        // Read by hand: in Razor Pages "page" as a parameter means the page's own route.
        if (int.TryParse(Request.Query["page"], NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 1)
        {
            PageNumber = number;
        }

        Commits = await Reader.ListCommitsAsync(DiskPath, Branch.Tip, PageNumber, ct: ct);
        Checks = await checks.ListAsync(Access.Repo.Id, [.. Commits.Items.Select(c => c.Id)], ct);
        Tags = (await Reader.ListTagsAsync(DiskPath, ct)).Tags.Where(tag => tag.Commit is not null).ToLookup(tag => tag.Commit!, tag => tag.Name);
        return Page();
    }

    public string LinkTo(int page)
    {
        var link = $"{Path}?branch={Uri.EscapeDataString(Branch!.Name)}";
        return page > 1 ? string.Create(CultureInfo.InvariantCulture, $"{link}&page={page}") : link;
    }
}
