using System.Data.Common;
using JustGitNet.Data;
using JustGitNet.Git;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Learning;

/// <summary>
/// Remembers which git steps a user has tried. It is a game for one: nobody sees another's stations, and
/// nothing depends on them. So nothing here may make a push or a page fail either.
/// </summary>
public sealed class Journey(AppDbContext db, GitReader reader, TimeProvider time, ILogger<Journey> logger)
{
    private const string BranchPrefix = "refs/heads/";
    private const string TagPrefix = "refs/tags/";

    public async Task<IReadOnlyList<StationVisit>> ListAsync(int userId, CancellationToken ct = default) =>
        await db.StationVisits.AsNoTracking().Where(v => v.UserId == userId).ToListAsync(ct);

    public Task ReachAsync(int userId, Station station) => TryAsync(async () =>
    {
        if (!await db.StationVisits.AnyAsync(v => v.UserId == userId && v.Station == station))
        {
            await AddAsync(userId, station);
        }
    });

    /// <summary>Call it once git has taken the push. Commands git refused are told apart here.</summary>
    public Task ReachByPushAsync(int userId, string repoPath, IReadOnlyList<RefCommand> commands) => TryAsync(async () =>
    {
        var missing = new HashSet<Station>([Station.Push, Station.Branch, Station.Merge, Station.Tag]);
        missing.ExceptWith((await ListAsync(userId)).Select(v => v.Station));
        if (missing.Count == 0)
        {
            return;
        }

        var landed = await reader.FindLandedAsync(repoPath, commands);
        if (landed.Count == 0)
        {
            return;
        }

        var reached = new HashSet<Station>([Station.Push]);
        if (landed.Any(c => c.IsCreate && c.RefName.StartsWith(TagPrefix, StringComparison.Ordinal)))
        {
            reached.Add(Station.Tag);
        }

        var branches = landed.Where(c => c.RefName.StartsWith(BranchPrefix, StringComparison.Ordinal)).ToList();
        if (missing.Contains(Station.Branch) && branches.Any(c => c.IsCreate))
        {
            var head = await reader.ReadHeadAsync(repoPath);
            if (branches.Any(c => c.IsCreate && c.RefName != head))
            {
                reached.Add(Station.Branch);
            }
        }

        // Only what a branch gained: a new one may bring merges from years ago.
        if (missing.Contains(Station.Merge)
            && branches.FirstOrDefault(c => !c.IsCreate) is { } update
            && await reader.HasMergeAsync(repoPath, update.OldId, update.NewId))
        {
            reached.Add(Station.Merge);
        }

        foreach (var station in reached.Intersect(missing).Order())
        {
            await AddAsync(userId, station);
        }
    });

    /// <summary>The stations the user has not been told about. The next call no longer returns them.</summary>
    public async Task<IReadOnlyList<Station>> TakeNewAsync(int userId)
    {
        IReadOnlyList<Station> found = [];
        await TryAsync(async () =>
        {
            var visits = db.StationVisits.Where(v => v.UserId == userId && !v.IsSeen);
            var unseen = await visits.Select(v => v.Station).ToListAsync();
            if (unseen.Count > 0)
            {
                await visits.Where(v => unseen.Contains(v.Station)).ExecuteUpdateAsync(set => set.SetProperty(v => v.IsSeen, true));
                found = [.. unseen.Order()];
            }
        });
        return found;
    }

    // Two requests may bring the user there at the same moment.
    private Task AddAsync(int userId, Station station) => db.Database.ExecuteSqlAsync(
        $"INSERT OR IGNORE INTO StationVisits (UserId, Station, ReachedAt, IsSeen) VALUES ({userId}, {(int)station}, {time.GetUtcNow().UtcTicks}, 0)");

    private async Task TryAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception error) when (error is DbException or InvalidOperationException)
        {
            logger.LogError(error, "A step of the journey was not recorded");
        }
    }
}
