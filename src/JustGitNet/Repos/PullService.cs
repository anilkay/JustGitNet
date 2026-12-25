using System.Data.Common;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Learning;
using JustGitNet.Outside;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Repos;

/// <summary>A pull request in a list: how many comments it has, and what those who reviewed it say now.</summary>
public sealed record PullSummary(PullRequest Pull, int Comments, int Approvals, int Objections);

/// <summary>What somebody says of the changes. It is outdated once the source has other commits.</summary>
public sealed record PullReview(User User, bool IsApproval, bool IsOutdated);

/// <summary>
/// Requests to merge one branch into another, and what is said about them. Merging moves a branch, so it needs the same
/// rights as a push to it.
/// </summary>
public sealed class PullService(
    AppDbContext db, AccessService access, GitReader reader, GitRunner git, Merger merger, PushLog pushes, PushEvents events, Journey journey,
    TimeProvider time, ILogger<PullService> logger)
{
    public const int MaxTitleLength = 200;
    public const int MaxTextLength = 20_000;
    public const int PageSize = 30;

    /// <summary>Of comments and the like on one pull request. The page shows them all.</summary>
    public const int MaxEvents = 1000;

    private const string BranchPrefix = "refs/heads/";

    // ---- Reading ----

    public Task<int> CountOpenAsync(int repoId, CancellationToken ct = default) =>
        db.PullRequests.CountAsync(p => p.RepositoryId == repoId && p.State == PullState.Open, ct);

    public async Task<(IReadOnlyList<PullSummary> Items, bool HasNext)> ListAsync(int repoId, PullState state, int page, CancellationToken ct = default)
    {
        var found = await db.PullRequests.AsNoTracking().Include(p => p.Author)
            .Where(p => p.RepositoryId == repoId && p.State == state).OrderByDescending(p => p.Number)
            .Skip((int)Math.Min((page - 1L) * PageSize, int.MaxValue)).Take(PageSize + 1).ToListAsync(ct);
        return (await SummariseAsync([.. found.Take(PageSize)], ct), found.Count > PageSize);
    }

    /// <summary>The newest open ones of any of these repositories.</summary>
    public async Task<IReadOnlyList<PullSummary>> ListOpenAsync(IReadOnlyCollection<int> repoIds, int count, CancellationToken ct = default) =>
        await SummariseAsync(
            await db.PullRequests.AsNoTracking().Include(p => p.Author)
                .Where(p => p.State == PullState.Open && repoIds.Contains(p.RepositoryId)).OrderByDescending(p => p.Id).Take(count).ToListAsync(ct),
            ct);

    private async Task<IReadOnlyList<PullSummary>> SummariseAsync(List<PullRequest> pulls, CancellationToken ct)
    {
        var ids = pulls.ConvertAll(p => p.Id);
        var entries = (await db.PullEvents.AsNoTracking().Where(e => ids.Contains(e.PullRequestId) && e.Kind <= PullEventKind.ChangesRequested).OrderBy(e => e.Id)
            .Select(e => new { e.PullRequestId, e.UserId, e.Kind, HasText = e.Text != "" }).ToListAsync(ct)).ToLookup(e => e.PullRequestId);
        return pulls.ConvertAll(pull =>
        {
            var last = entries[pull.Id].Where(e => e.Kind != PullEventKind.Comment).GroupBy(e => e.UserId).Select(g => g.Last().Kind).ToList();
            return new PullSummary(
                pull, entries[pull.Id].Count(e => e.HasText),
                last.Count(kind => kind == PullEventKind.Approved), last.Count(kind => kind == PullEventKind.ChangesRequested));
        });
    }

    /// <summary>With its author and everything said about it, the oldest first.</summary>
    public Task<PullRequest?> FindAsync(int repoId, int number, CancellationToken ct = default) =>
        db.PullRequests.AsNoTracking().Include(p => p.Author).Include(p => p.Events.OrderBy(e => e.Id)).ThenInclude(e => e.User)
            .SingleOrDefaultAsync(p => p.RepositoryId == repoId && p.Number == number, ct);

    /// <summary>The number of the open one for these branches.</summary>
    public Task<int?> FindOpenAsync(int repoId, string source, string target, CancellationToken ct = default) =>
        db.PullRequests.Where(p => p.RepositoryId == repoId && p.State == PullState.Open && p.Source == source && p.Target == target)
            .Select(p => (int?)p.Number).SingleOrDefaultAsync(ct);

    /// <summary>The last word of each who reviewed it.</summary>
    public static IReadOnlyList<PullReview> ReviewsOf(PullRequest pull, string? head) =>
        [.. pull.Events.Where(e => e.Kind is PullEventKind.Approved or PullEventKind.ChangesRequested)
            .GroupBy(e => e.UserId).Select(g => g.Last())
            .Select(e => new PullReview(e.User, e.Kind == PullEventKind.Approved, IsOutdated: head is not null && e.CommitId != head))];

    // ---- Rights ----

    /// <summary>Whether the user may say something about it. Whoever may read the repository may.</summary>
    public static bool CanTalk(RepoAccess repo) => !repo.Repo.IsArchived;

    /// <summary>Whether the user may change its texts, close it and open it again.</summary>
    public static bool CanManage(User user, RepoAccess repo, PullRequest pull) =>
        !repo.Repo.IsArchived && (pull.AuthorId == user.Id || repo.Level >= RepoLevel.Write);

    public static bool CanDelete(User user, RepoAccess repo, PullEvent entry) =>
        !repo.Repo.IsArchived && entry.Kind == PullEventKind.Comment && (entry.UserId == user.Id || repo.Level == RepoLevel.Full);

    /// <summary>The same as for a push to the target, and for the deletion of the source.</summary>
    public async Task<(bool CanMerge, bool CanDeleteSource)> RightsAsync(User user, RepoAccess repo, PullRequest pull, BranchInfo? source, CancellationToken ct = default)
    {
        var rights = await access.BranchRightsAsync(user, repo, ct);
        return (rights(pull.Target).CanPush, source is { IsDefault: false } && rights(pull.Source) is { CanPush: true, CanForce: true });
    }

    // ---- Changing ----

    /// <summary>The branches must be from the list of the repository.</summary>
    public async Task<(OpResult Result, int Number)> OpenAsync(
        User user, RepoAccess repo, string repoPath, BranchInfo source, BranchInfo target, string? title, string? description, CancellationToken ct = default)
    {
        if (!CanTalk(repo))
        {
            return (OpResult.Forbidden, 0);
        }

        var (cleanTitle, text) = (CleanTitle(title), CleanText(description));
        if (Check(cleanTitle, text) is { } problem)
        {
            return (problem, 0);
        }

        if (await reader.CountMissingAsync(repoPath, source.Tip, target.Tip, ct) is not > 0)
        {
            return (OpResult.Invalid($"PR açılamaz: {source.Name} branch'inde, {target.Name} branch'ine merge edilebilecek bir commit yok."), 0);
        }

        const int attempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            if (await FindOpenAsync(repo.Repo.Id, source.Name, target.Name, ct) is { } open)
            {
                return (OpResult.Invalid($"Bu iki branch için zaten açık bir PR var: #{open}."), open);
            }

            var pull = new PullRequest
            {
                RepositoryId = repo.Repo.Id,
                Number = (await db.PullRequests.Where(p => p.RepositoryId == repo.Repo.Id).MaxAsync(p => (int?)p.Number, ct) ?? 0) + 1,
                Title = cleanTitle,
                Description = text,
                Source = source.Name,
                Target = target.Name,
                AuthorId = user.Id,
                CreatedAt = time.GetUtcNow(),
            };
            db.Add(pull);
            try
            {
                await db.SaveChangesAsync(ct);
                events.AnnouncePull(user, repo.Repo.Id, pull.Number, "opened");
                return (OpResult.Ok, pull.Number);
            }
            catch (DbUpdateException error) when (error.IsUniqueViolation() && attempt < attempts)
            {
                // Somebody else has just opened one: with the same number, or for the same branches.
            }
            finally
            {
                db.Entry(pull).State = EntityState.Detached;
            }
        }
    }

    public async Task<OpResult> EditAsync(User user, RepoAccess repo, PullRequest pull, string? title, string? description)
    {
        if (!CanManage(user, repo, pull))
        {
            return OpResult.Forbidden;
        }

        var (cleanTitle, text) = (CleanTitle(title), CleanText(description));
        if (Check(cleanTitle, text) is { } problem)
        {
            return problem;
        }

        await db.PullRequests.Where(p => p.Id == pull.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Title, cleanTitle).SetProperty(p => p.Description, text));
        return OpResult.Ok;
    }

    /// <summary>A comment, or a review of what the source has at this moment.</summary>
    /// <param name="seen">The last commit of the source on the page the user saw.</param>
    public async Task<OpResult> SayAsync(User user, RepoAccess repo, PullRequest pull, PullEventKind kind, string? text, BranchInfo? source, string? seen)
    {
        if (!CanTalk(repo))
        {
            return OpResult.Forbidden;
        }

        var clean = CleanText(text);
        var isReview = kind is PullEventKind.Approved or PullEventKind.ChangesRequested;
        if (!isReview && kind != PullEventKind.Comment)
        {
            return OpResult.NotFound;
        }

        if (isReview && pull.AuthorId == user.Id)
        {
            return OpResult.Invalid("Kendi PR'ınızı onaylayamaz ya da değişiklik isteyemezsiniz.");
        }

        if (isReview && (pull.State != PullState.Open || source is null))
        {
            return OpResult.Invalid("Bu PR artık açık değil.");
        }

        if (isReview && seen != source!.Tip)
        {
            return OpResult.Invalid("Siz bakarken bu PR'a yeni commit geldi. Son hâline bakıp yeniden deneyin.");
        }

        if (clean.Length == 0 && kind != PullEventKind.Approved)
        {
            return OpResult.Invalid(isReview ? "Neyin değişmesi gerektiğini yazın." : "Yorum boş olamaz.");
        }

        if (clean.Length > MaxTextLength)
        {
            return OpResult.Invalid($"Yorum en fazla {MaxTextLength} karakter olabilir.");
        }

        if (await db.PullEvents.CountAsync(e => e.PullRequestId == pull.Id) >= MaxEvents)
        {
            return OpResult.Invalid("Bu PR'a daha fazla yorum yazılamaz.");
        }

        await AddAsync(user, pull, kind, clean, isReview ? source!.Tip : null);
        return OpResult.Ok;
    }

    public async Task<OpResult> DeleteCommentAsync(User user, RepoAccess repo, PullRequest pull, int id)
    {
        if (pull.Events.Find(e => e.Id == id) is not { } entry)
        {
            return OpResult.NotFound;
        }

        if (!CanDelete(user, repo, entry))
        {
            return OpResult.Forbidden;
        }

        await db.PullEvents.Where(e => e.Id == id).ExecuteDeleteAsync();
        return OpResult.Ok;
    }

    public async Task<OpResult> CloseAsync(User user, RepoAccess repo, string repoPath, PullRequest pull, BranchInfo? source, BranchInfo? target)
    {
        if (!CanManage(user, repo, pull))
        {
            return OpResult.Forbidden;
        }

        return await EndAsync(user, repoPath, pull, PullState.Closed, target?.Tip, source?.Tip)
            ? OpResult.Ok
            : OpResult.Invalid("Bu PR artık açık değil.");
    }

    public async Task<OpResult> ReopenAsync(User user, RepoAccess repo, PullRequest pull, BranchInfo? source, BranchInfo? target)
    {
        if (!CanManage(user, repo, pull))
        {
            return OpResult.Forbidden;
        }

        if (source is null || target is null)
        {
            return OpResult.Invalid($"{(source is null ? pull.Source : pull.Target)} branch'i artık yok. Yeniden push'lanırsa bu PR da yeniden açılabilir.");
        }

        try
        {
            var changed = await db.PullRequests.Where(p => p.Id == pull.Id && p.State == PullState.Closed).ExecuteUpdateAsync(set => set
                .SetProperty(p => p.State, PullState.Open).SetProperty(p => p.EndedAt, (DateTimeOffset?)null)
                .SetProperty(p => p.BaseId, (string?)null).SetProperty(p => p.HeadId, (string?)null));
            if (changed == 0)
            {
                return OpResult.Invalid("Yalnızca kapatılmış bir PR yeniden açılabilir.");
            }
        }
        catch (DbException error) when (DbErrors.IsUniqueViolation(error))
        {
            return OpResult.Invalid($"Bu iki branch için başka bir PR açık: #{await FindOpenAsync(pull.RepositoryId, pull.Source, pull.Target)}.");
        }

        await AddAsync(user, pull, PullEventKind.Reopened);
        events.AnnouncePull(user, pull.RepositoryId, pull.Number, "reopened");
        return OpResult.Ok;
    }

    /// <summary>Merges it, if there is no conflict and the source is still what the user saw.</summary>
    public async Task<OpResult> MergeAsync(
        User user, RepoAccess repo, string repoPath, PullRequest pull, BranchInfo? source, BranchInfo? target, string? seen, bool squash, bool deleteSource)
    {
        var (canMerge, canDeleteSource) = await RightsAsync(user, repo, pull, source);
        if (!canMerge)
        {
            return OpResult.Forbidden;
        }

        if (pull.State != PullState.Open || source is null || target is null)
        {
            return OpResult.Invalid("Bu PR artık açık değil.");
        }

        if (seen != source.Tip)
        {
            return OpResult.Invalid("Siz bakarken bu PR'a yeni commit geldi. Son hâline bakıp yeniden deneyin.");
        }

        if (await reader.CountMissingAsync(repoPath, source.Tip, target.Tip) is not > 0)
        {
            return OpResult.Invalid("Merge edilecek bir şey yok.");
        }

        var me = new Person(user.Username, $"{user.Username}@justgitnet.invalid");
        var message = squash
            ? $"{pull.Title} (#{pull.Number})\n{(pull.Description.Length > 0 ? $"\n{pull.Description}\n" : "")}"
            : $"Merge branch '{pull.Source}' (#{pull.Number})\n\n{pull.Title}\n";
        var author = squash ? await merger.FindAuthorAsync(repoPath, source.Tip) ?? me : me;
        if (squash)
        {
            // Only one can be its author. The others keep their part in it as git's custom has it.
            message = CoAuthors.AddTo(message, await merger.ListPeopleAsync(repoPath, source.Tip, target.Tip, author));
        }

        if (await merger.MergeAsync(repoPath, target.Tip, source.Tip, squash, message, author, me) is not { } commit)
        {
            return OpResult.Invalid("Conflict var, bu yüzden merge edilmedi.");
        }

        var merge = new RefCommand(target.Tip, commit, BranchPrefix + target.Name);
        if (!await pushes.ChangeAsync(user, repo.Repo.Id, repoPath, merge, pullNumber: pull.Number))
        {
            return OpResult.Invalid($"{target.Name} branch'i bu sırada değişti, bu yüzden merge edilmedi. Yeniden deneyin.");
        }

        // From here on it is merged, whatever becomes of the rest.
        await EndAsync(user, repoPath, pull, PullState.Merged, target.Tip, source.Tip, commit);
        var now = time.GetUtcNow();
        await db.Repositories.Where(r => r.Id == repo.Repo.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.LastPushAt, now));
        List<RefCommand> landed = [merge];
        if (deleteSource && canDeleteSource)
        {
            var deletion = new RefCommand(source.Tip, new string('0', source.Tip.Length), BranchPrefix + source.Name);
            if (await pushes.ChangeAsync(user, repo.Repo.Id, repoPath, deletion, pullNumber: pull.Number))
            {
                landed.Add(deletion);
            }
        }

        await SettleAsync(user, repo.Repo.Id, repoPath, landed);
        await journey.ReachByPushAsync(user, repoPath, [merge]);
        return OpResult.Ok;
    }

    // ---- After a push ----

    /// <summary>
    /// Call it after branches have changed. What was merged with git is merged here too, and without one of its branches a pull
    /// request is closed. The push has landed, so nothing here may make it fail.
    /// </summary>
    public async Task SettleAsync(User user, int repoId, string repoPath, IReadOnlyList<RefCommand> landed)
    {
        try
        {
            var changes = landed.Where(c => c.RefName.StartsWith(BranchPrefix, StringComparison.Ordinal) && !c.IsCreate)
                .ToDictionary(c => c.RefName[BranchPrefix.Length..], StringComparer.Ordinal);
            if (changes.Count == 0)
            {
                return;
            }

            var affected = (await db.PullRequests.AsNoTracking().Where(p => p.RepositoryId == repoId && p.State == PullState.Open).ToListAsync())
                .Where(p => changes.ContainsKey(p.Target) || changes.GetValueOrDefault(p.Source) is { IsDelete: true }).ToList();
            if (affected.Count == 0)
            {
                return;
            }

            var tips = (await reader.ListBranchesAsync(repoPath)).ToDictionary(b => b.Name, b => b.Tip, StringComparer.Ordinal);
            foreach (var group in affected.GroupBy(p => p.Target))
            {
                var target = changes.GetValueOrDefault(group.Key);
                var arrived = target is { IsDelete: false }
                    ? await reader.ListArrivedAsync(repoPath, target.OldId, target.NewId, [.. group.Select(p => TipOf(p.Source)).OfType<string>()])
                    : new HashSet<string>();
                foreach (var pull in group)
                {
                    var source = TipOf(pull.Source);
                    if (source is not null && arrived.Contains(source))
                    {
                        await EndAsync(user, repoPath, pull, PullState.Merged, target!.OldId, source);
                    }
                    else if (target is { IsDelete: true } || !tips.ContainsKey(pull.Source))
                    {
                        await EndAsync(user, repoPath, pull, PullState.Closed, target?.OldId ?? tips.GetValueOrDefault(pull.Target), source);
                    }
                }
            }

            // Of a branch that has just been deleted, the place where it was.
            string? TipOf(string branch) => tips.GetValueOrDefault(branch) ?? changes.GetValueOrDefault(branch)?.OldId;
        }
        catch (Exception error) when (error is DbException or DbUpdateException or InvalidOperationException or IOException)
        {
            logger.LogError(error, "The pull requests of repository {Id} were not updated after a push by {User}", repoId, user.Username);
        }
    }

    /// <summary>False if it is no longer open.</summary>
    private async Task<bool> EndAsync(
        User user, string repoPath, PullRequest pull, PullState state, string? baseId, string? headId, string? mergeId = null)
    {
        if (baseId is null || headId is null)
        {
            (baseId, headId) = (null, null);
        }
        else
        {
            // Without them, git would delete the commits some time after the branch is gone.
            var folder = $"{PushLog.HiddenPrefix}/pulls/{pull.Number}";
            var kept = await git.RunAsync(
                ["--git-dir", repoPath, "update-ref", "--stdin"], input: $"update {folder}/base {baseId}\nupdate {folder}/head {headId}\n");
            if (kept.ExitCode != 0)
            {
                logger.LogError("The commits of pull request {Number} are not kept: {Error}", pull.Number, kept.Error.Trim());
                (baseId, headId) = (null, null);
            }
        }

        DateTimeOffset? now = time.GetUtcNow();
        var changed = await db.PullRequests.Where(p => p.Id == pull.Id && p.State == PullState.Open).ExecuteUpdateAsync(set => set
            .SetProperty(p => p.State, state).SetProperty(p => p.EndedAt, now)
            .SetProperty(p => p.BaseId, baseId).SetProperty(p => p.HeadId, headId).SetProperty(p => p.MergeId, mergeId));
        if (changed == 0)
        {
            return false;
        }

        await AddAsync(user, pull, state == PullState.Merged ? PullEventKind.Merged : PullEventKind.Closed);
        events.AnnouncePull(user, pull.RepositoryId, pull.Number, "closed");
        return true;
    }

    private async Task AddAsync(User user, PullRequest pull, PullEventKind kind, string text = "", string? commit = null)
    {
        var entry = new PullEvent { PullRequestId = pull.Id, UserId = user.Id, At = time.GetUtcNow(), Kind = kind, Text = text, CommitId = commit };
        db.Add(entry);
        try
        {
            await db.SaveChangesAsync();
        }
        finally
        {
            db.Entry(entry).State = EntityState.Detached;
        }
    }

    // ---- Texts ----

    private static OpResult? Check(string title, string text) =>
        title.Length == 0 ? OpResult.Invalid("Başlık boş olamaz.")
        : title.Length > MaxTitleLength ? OpResult.Invalid($"Başlık en fazla {MaxTitleLength} karakter olabilir.")
        : text.Length > MaxTextLength ? OpResult.Invalid($"Açıklama en fazla {MaxTextLength} karakter olabilir.")
        : null;

    private static string CleanTitle(string? title) => string.Concat((title ?? "").Select(c => char.IsControl(c) ? ' ' : c)).Trim();

    /// <summary>It becomes part of a commit's message, where git accepts no NUL.</summary>
    private static string CleanText(string? text) =>
        string.Concat((text ?? "").ReplaceLineEndings("\n").Where(c => !char.IsControl(c) || c is '\n' or '\t')).Trim();
}
