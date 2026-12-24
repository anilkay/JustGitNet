using JustGitNet.Access;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class SearchModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, CodeSearch search)
    : RepoPageModel(access, repos, reader, options)
{
    /// <summary>Stands for all branches in the address. No branch can have this name.</summary>
    public const string Everywhere = "*";

    /// <summary>As it was typed.</summary>
    public string Typed { get; private set; } = "";

    /// <summary>What was searched for; null if nothing was, or if it was too short or too long.</summary>
    public string? Query { get; private set; }

    /// <summary>The branch searched, or null for all of them.</summary>
    public BranchInfo? Branch { get; private set; }

    public SearchResult? Result { get; private set; }

    public CommitResult Commits { get; private set; } = new([], IsCut: false, IsLate: false);

    public async Task<IActionResult> OnGetAsync(string owner, string repo, string? q, string? branch, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct))
        {
            return NotFound();
        }

        Branch = branch == Everywhere ? null : string.IsNullOrEmpty(branch) ? Branches.FirstOrDefault() : Branches.FirstOrDefault(b => b.Name == branch);
        if (Branch is null && branch != Everywhere && !string.IsNullOrEmpty(branch))
        {
            return NotFound();
        }

        Typed = q ?? "";
        Query = CodeSearch.Clean(q);
        if (Query is not null && Branches.Count > 0)
        {
            var where = Branch is null ? Branches : [Branch];
            Commits = await search.FindCommitsAsync(DiskPath, Query, where, ct);
            Result = await search.FindAsync(DiskPath, Query, where, ct);
        }

        return Page();
    }

    public string LinkToFile(string path, string branch) => LinkTo(path, "files", Branches.First(b => b.Name == branch), null);

    /// <summary>The lines without the space that all of them begin with, which would push the text out of a small screen.</summary>
    public static IEnumerable<FoundLine> Unindent(IReadOnlyList<FoundLine> lines)
    {
        var first = lines[0].Text;
        var common = lines.Min(line => line.Text.TakeWhile((c, i) => c is ' ' or '\t' && i < first.Length && first[i] == c).Count());
        return lines.Select(line => line with { Text = line.Text[common..] });
    }

    public string LinkToEverywhere => $"{Path}/search?q={Uri.EscapeDataString(Typed)}&branch={Uri.EscapeDataString(Everywhere)}";
}
