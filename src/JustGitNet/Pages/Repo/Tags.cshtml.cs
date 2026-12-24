using JustGitNet.Access;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class TagsModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options)
    : RepoPageModel(access, repos, reader, options)
{
    public IReadOnlyList<TagInfo> Tags { get; private set; } = [];

    public bool IsCut { get; private set; }

    public async Task<IActionResult> OnGetAsync(string owner, string repo, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct))
        {
            return NotFound();
        }

        (Tags, IsCut) = await Reader.ListTagsAsync(DiskPath, ct);
        return Page();
    }
}
