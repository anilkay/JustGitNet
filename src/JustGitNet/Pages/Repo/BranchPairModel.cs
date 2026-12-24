using JustGitNet.Access;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

/// <summary>A page about what one branch has and another does not.</summary>
public abstract class BranchPairModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options)
    : RepoPageModel(access, repos, reader, options)
{
    public BranchInfo? Branch { get; private set; }

    public BranchInfo? Into { get; private set; }

    /// <summary>Address of another page about the same two branches.</summary>
    public string LinkTo(string page) =>
        $"{Path}/{page}?branch={Uri.EscapeDataString(Branch!.Name)}&into={Uri.EscapeDataString(Into!.Name)}";

    /// <summary>
    /// Finds the two branches named in the address; without names, the newest one and the default one. False if a name
    /// is unknown; the page must then answer 404.
    /// </summary>
    protected bool Choose(string? branch, string? into)
    {
        // Only branches from the list are accepted, so the text from the address never reaches git.
        Into = string.IsNullOrEmpty(into) ? Branches.FirstOrDefault() : Branches.FirstOrDefault(b => b.Name == into);
        Branch = string.IsNullOrEmpty(branch) ? Branches.FirstOrDefault(b => b != Into) : Branches.FirstOrDefault(b => b.Name == branch);
        return (Into is not null || string.IsNullOrEmpty(into)) && (Branch is not null || string.IsNullOrEmpty(branch));
    }
}
