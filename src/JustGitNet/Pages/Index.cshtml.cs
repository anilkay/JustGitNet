using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Learning;
using JustGitNet.Pages.Repo;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JustGitNet.Pages;

public sealed class IndexModel(AccessService access, Journey journey, PushLog pushes, StorageService storage) : PageModel
{
    /// <summary>From here on there is a field to find one.</summary>
    public const int ManyRepos = 6;

    private const int MaxPushes = 8;

    public IReadOnlyList<RepoAccess> Repos { get; private set; } = [];

    /// <summary>With the full name of the repository.</summary>
    public IReadOnlyList<(RecentPush Push, string Repo)> Pushes { get; private set; } = [];

    public IReadOnlySet<Station> Reached { get; private set; } = new HashSet<Station>();

    /// <summary>For admins, if there is little space left.</summary>
    public DiskSpace? LowDisk { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        var user = HttpContext.CurrentUser();
        LowDisk = user.IsAdmin && storage.ReadDisk() is { IsLow: true } disk ? disk : null;
        Repos = await access.ListAsync(user, ct);
        var names = Repos.ToDictionary(item => item.Repo.Id, item => $"{item.Repo.Owner.Username}/{item.Repo.Name}");
        Pushes = [.. (await pushes.ListRecentAsync(names.Keys, MaxPushes, ct)).Select(push => (push, names[push.RepositoryId]))];
        Reached = (await journey.ListAsync(user.Id, ct)).Select(visit => visit.Station).ToHashSet();
    }

    /// <summary>The name of the first ref a push changed, and what the user did with it.</summary>
    public static (string Name, string Deed) Describe(RecentPush push)
    {
        var (name, kind) = PushesModel.Describe(push.First.RefName);
        return (name, push.First.Change switch
        {
            RefChange.Created => kind == "branch" ? "branch'ini açtı" : $"{kind}'ini ekledi",
            RefChange.Updated => $"branch'ine {push.First.Added} commit ekledi",
            RefChange.Deleted => $"{kind}'ini sildi",
            _ when push.IsUndo => $"{kind}'ini eski yerine döndürdü",
            _ when kind == "branch" => "branch'ine force push yaptı",
            _ => $"{kind}'ini taşıdı",
        });
    }

    public static string LevelName(RepoLevel level) => level switch
    {
        RepoLevel.Read => "Okuma",
        RepoLevel.Write => "Yazma",
        _ => "Tam yetki",
    };
}
