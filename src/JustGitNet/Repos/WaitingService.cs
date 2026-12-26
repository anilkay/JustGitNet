using System.Data.Common;
using JustGitNet.Data;
using JustGitNet.Git;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Repos;

/// <summary>What the user has to do about an open pull request.</summary>
public enum ReviewCall
{
    None,

    /// <summary>Nobody has reviewed it yet, and nobody in particular was asked to.</summary>
    First,

    /// <summary>The user was asked to review it.</summary>
    Asked,

    /// <summary>The user has, and there are commits since.</summary>
    Again,
}

/// <summary>An open pull request that waits for the user, and why.</summary>
/// <param name="HasObjection">The user opened it, and somebody wants what it has now to change.</param>
/// <param name="IsApproved">The user opened it, and what it has now is approved.</param>
/// <param name="Fixes">Proposals to it that nobody has applied or put aside.</param>
/// <param name="News">What others have said since the user looked at it last.</param>
/// <param name="IsNamed">Somebody has called the user by name since then.</param>
/// <param name="IsNewWork">An agent opened it for the user, who has not looked at it yet.</param>
public sealed record WaitingPull(PullRequest Pull, ReviewCall Review, bool HasObjection, bool IsApproved, int Fixes, int News, bool IsNamed, bool IsNewWork)
{
    public bool IsWaiting => Review != ReviewCall.None || HasObjection || IsApproved || Fixes > 0 || News > 0 || IsNamed || IsNewWork;
}

/// <summary>Finds what waits for a user in all repositories, so that nobody has to look through every pull request.</summary>
public sealed class WaitingService(AppDbContext db, RepoService repos, GitReader reader, ILogger<WaitingService> logger)
{
    /// <summary>The newest open ones are looked at. Beyond that, nobody keeps up anyway.</summary>
    private const int MaxPulls = 200;

    private sealed record Entry(int Id, int PullId, int UserId, PullEventKind Kind, bool IsAgent, string? CommitId, bool IsOpenFix);

    /// <param name="repoIds">Those the user may open and which are not archived.</param>
    public async Task<IReadOnlyList<WaitingPull>> ListAsync(User user, IReadOnlyCollection<int> repoIds, CancellationToken ct = default)
    {
        var pulls = await db.PullRequests.AsNoTracking().Include(p => p.Author).Include(p => p.Calls)
            .Where(p => p.State == PullState.Open && repoIds.Contains(p.RepositoryId)).OrderByDescending(p => p.Id).Take(MaxPulls).ToListAsync(ct);
        if (pulls.Count == 0)
        {
            return [];
        }

        var ids = pulls.ConvertAll(p => p.Id);
        var entries = (await db.PullEvents.Where(e => ids.Contains(e.PullRequestId) && e.Kind <= PullEventKind.ChangesRequested).OrderBy(e => e.Id)
            .Select(e => new Entry(e.Id, e.PullRequestId, e.UserId, e.Kind, e.Agent != null, e.CommitId, e.Fix != null && e.FixedBy == null && e.DoneById == null))
            .ToListAsync(ct)).ToLookup(e => e.PullId);
        var seen = await db.PullLooks.Where(l => l.UserId == user.Id && ids.Contains(l.PullRequestId)).ToDictionaryAsync(l => l.PullRequestId, l => l.LastEventId, ct);

        // An admin may write everywhere, but is not who others wait for in each repository.
        var own = (await db.Repositories.Where(r => r.OwnerId == user.Id).Select(r => r.Id)
            .Union(db.RepositoryAccess.Where(a => a.UserId == user.Id && a.Level == AccessLevel.Write).Select(a => a.RepositoryId)).ToListAsync(ct)).ToHashSet();

        // Only a review says something of commits, and only then git has to be asked for the newest.
        var tips = new Dictionary<(int, string), string>();
        foreach (var repoId in pulls.Where(p => ReviewsOf(p).Any(e => p.AuthorId == user.Id || e.UserId == user.Id)).Select(p => p.RepositoryId).Distinct())
        {
            foreach (var branch in await ListBranchesAsync(repoId, ct))
            {
                tips[(repoId, branch.Name)] = branch.Tip;
            }
        }

        return [.. pulls.Select(Judge).Where(item => item.IsWaiting)];

        IEnumerable<Entry> ReviewsOf(PullRequest pull) =>
            entries[pull.Id].Where(e => e.Kind != PullEventKind.Comment).GroupBy(e => e.UserId).Select(g => g.Last());

        WaitingPull Judge(PullRequest pull)
        {
            var isMine = pull.AuthorId == user.Id;
            var all = entries[pull.Id].ToList();
            var reviews = ReviewsOf(pull).ToList();
            var tip = tips.GetValueOrDefault((pull.RepositoryId, pull.Source));
            var current = reviews.Where(e => e.CommitId == tip).ToList();
            var hasLooked = seen.TryGetValue(pull.Id, out var last);

            // What the user has said was said with the rest in sight.
            var said = all.LastOrDefault(IsOwnWord);
            var call = pull.Calls.Find(c => c.UserId == user.Id);
            var isAsked = call is { IsReviewer: true };
            var news = isMine || said is not null || isAsked ? all.Count(e => e.Id > Math.Max(last, said?.Id ?? 0) && !IsOwnWord(e)) : 0;
            var review = isMine ? ReviewCall.None
                : reviews.Find(e => e.UserId == user.Id) is { } word ? tip is not null && word.CommitId != tip ? ReviewCall.Again : ReviewCall.None
                : isAsked ? ReviewCall.Asked
                : own.Contains(pull.RepositoryId) && reviews.Count == 0 && !pull.Calls.Exists(c => c.IsReviewer) ? ReviewCall.First : ReviewCall.None;
            var hasObjection = current.Exists(e => e.Kind == PullEventKind.ChangesRequested);
            return new WaitingPull(
                pull, review, isMine && hasObjection, isMine && !hasObjection && current.Exists(e => e.Kind == PullEventKind.Approved),
                isMine ? all.Count(e => e.IsOpenFix) : 0, news,
                call?.NamedIn is { } named && named > Math.Max(hasLooked ? last : -1, said?.Id ?? -1), isMine && pull.Agent is not null && !hasLooked);
        }

        bool IsOwnWord(Entry entry) => entry.UserId == user.Id && !entry.IsAgent;
    }

    /// <summary>Call it when the user looks at a pull request. What it says at that moment is no news any more.</summary>
    public async Task LookAsync(User user, PullRequest pull, CancellationToken ct = default)
    {
        // A comment that named the user may have been deleted since.
        var last = Math.Max(pull.Events.Count > 0 ? pull.Events.Max(e => e.Id) : 0, pull.Calls.Find(c => c.UserId == user.Id)?.NamedIn ?? 0);
        var known = await db.PullLooks.Where(l => l.PullRequestId == pull.Id && l.UserId == user.Id).Select(l => (int?)l.LastEventId).SingleOrDefaultAsync(ct);
        if (known >= last)
        {
            return;
        }

        try
        {
            if (known is null)
            {
                await db.Database.ExecuteSqlAsync($"INSERT INTO PullLooks (PullRequestId, UserId, LastEventId) VALUES ({pull.Id}, {user.Id}, {last}) ON CONFLICT DO NOTHING", ct);
            }

            await db.PullLooks.Where(l => l.PullRequestId == pull.Id && l.UserId == user.Id && l.LastEventId < last)
                .ExecuteUpdateAsync(set => set.SetProperty(l => l.LastEventId, last), ct);
        }
        catch (DbException error)
        {
            // It has just been deleted, or the disk is full. The page can be shown all the same.
            logger.LogWarning(error, "It was not saved that {User} has seen pull request {Id}", user.Username, pull.Id);
        }
    }

    /// <summary>None if the repository cannot be read: the list of what waits must not keep the home page away.</summary>
    private async Task<IReadOnlyList<BranchInfo>> ListBranchesAsync(int repoId, CancellationToken ct)
    {
        try
        {
            return await reader.ListBranchesAsync(repos.PathOf(repoId), ct);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException)
        {
            logger.LogError(error, "The branches of repository {Id} cannot be read", repoId);
            return [];
        }
    }
}
