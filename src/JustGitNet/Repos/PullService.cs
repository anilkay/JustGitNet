using System.Data.Common;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Learning;
using JustGitNet.Outside;
using JustGitNet.Web;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Repos;

/// <summary>A pull request in a list: how many comments it has, and what those who reviewed it say now.</summary>
public sealed record PullSummary(PullRequest Pull, int Comments, int Approvals, int Objections);

/// <summary>How many were merged in each month, how long the one in the middle was open until then, and how many are open now.</summary>
public sealed record PullStats(IReadOnlyList<(DateOnly Month, int Merged)> Months, TimeSpan? Median, int Open)
{
    public const int MonthCount = 12;
}

/// <summary>What somebody says of the changes. It is outdated once the source has other commits.</summary>
public sealed record PullReview(User User, bool IsApproval, string CommitId, bool IsOutdated);

/// <summary>What a branch rule asks of a pull request into such a branch, and what there is of it.</summary>
/// <param name="Against">Those whose last word is that something must change. Until they approve, it cannot be merged.</param>
/// <param name="Checks">What must have passed on the last commit, and what came of it.</param>
public sealed record PullDemand(int Needed, int Given, IReadOnlyList<string> Against, IReadOnlyList<PullCheck> Checks)
{
    private bool IsApproved => Given >= Needed && Against.Count == 0;

    public bool IsMet => IsApproved && Checks.All(c => c.State == CheckState.Success);

    /// <summary>Whether there is anything to say about it.</summary>
    public bool IsWorthTelling => Needed > 0 || Checks.Count > 0 || !IsMet;

    /// <summary>What there is, once it is met.</summary>
    public string Praise => (Needed, Checks.Count) switch
    {
        ( > 0, 0) => $"Gereken {Needed} onay var.",
        (0, _) => "Gereken kontroller geçti.",
        _ => $"Gereken {Needed} onay var, kontroller de geçti.",
    };

    /// <summary>All that is missing, so that nobody waits for an approval and then learns of a failed check.</summary>
    public string Problem => string.Join(' ', new[]
    {
        Against.Count > 0 ? $"{string.Join(", ", Against)} değişiklik istedi. Yeni hâlini onaylayınca merge edilebilir."
            : IsApproved ? null
            : $"Merge için {Needed} onay gerekiyor, {(Given == 0 ? "henüz yok" : $"şimdilik {Given} tane var")}.",
        Checks.All(c => c.State == CheckState.Success) ? null
            : $"Merge için şu kontrollerin geçmesi gerekiyor: {string.Join(", ", Checks.Where(c => c.State != CheckState.Success).Select(c => $"{c.Name} ({c.Word})"))}.",
    }.OfType<string>());
}

/// <summary>The result of one check, or null if there is none that counts. IsOwn tells that those who wrote the code have sent one.</summary>
public sealed record PullCheck(string Name, CheckState? State, bool IsOwn)
{
    public string Word => State switch
    {
        CheckState.Failure => "başarısız",
        CheckState.Pending => "sürüyor",
        _ => IsOwn ? "sonucu kodu gönderen bildirdi, sayılmaz" : "sonuç gelmedi",
    };
}

/// <summary>Other lines for those from the first one to the one a comment is on. The numbers are those of the page.</summary>
/// <param name="Text">What shall stand there; nothing to delete them.</param>
public sealed record ProposedFix(string RepoPath, int FirstLine, string Text);

/// <summary>What shall stand in the place of one conflict.</summary>
/// <param name="Choice">"target", "source", "both" or "own".</param>
/// <param name="Own">The lines the user has written, with "\n" at the end of each.</param>
public sealed record ConflictPick(string Choice, string Own);

/// <summary>
/// Requests to merge one branch into another, and what is said about them. Merging moves a branch, so it needs the same
/// rights as a push to it.
/// </summary>
public sealed class PullService(
    AppDbContext db, AccessService access, GitReader reader, GitRunner git, Merger merger, LineFixer fixer, ConflictSolver solver, SecretScanner scanner, PushLog pushes, PushEvents events, Journey journey, RepoService repos,
    TimeProvider time, ILogger<PullService> logger)
{
    public const int MaxTitleLength = 200;
    public const int MaxTextLength = 20_000;
    public const int PageSize = 30;

    /// <summary>Of comments and the like on one pull request. The page shows them all.</summary>
    public const int MaxEvents = 1000;

    /// <summary>Of agents on one pull request, so that one gone astray leaves room for people.</summary>
    public const int MaxAgentEvents = 200;

    /// <summary>So many lines a proposal can replace.</summary>
    public const int MaxFixLines = 50;

    private const string BranchPrefix = "refs/heads/";

    // ---- Reading ----

    public Task<int> CountOpenAsync(int repoId, CancellationToken ct = default) =>
        db.PullRequests.CountAsync(p => p.RepositoryId == repoId && p.State == PullState.Open, ct);

    /// <summary>What was merged into a branch in the last twelve months, this one included, with pull requests.</summary>
    public async Task<PullStats> CountMergedAsync(int repoId, string target, DateTimeOffset now, CancellationToken ct = default)
    {
        var first = new DateOnly(now.UtcDateTime.Year, now.UtcDateTime.Month, 1).AddMonths(1 - PullStats.MonthCount);
        var start = new DateTimeOffset(first, TimeOnly.MinValue, TimeSpan.Zero);
        var into = db.PullRequests.Where(p => p.RepositoryId == repoId && p.Target == target);
        var merged = (await into.Where(p => p.State == PullState.Merged && p.EndedAt >= start).Select(p => new { p.CreatedAt, p.EndedAt }).ToListAsync(ct))
            .ConvertAll(p => (At: p.EndedAt!.Value.UtcDateTime, Took: p.EndedAt.Value - p.CreatedAt));
        var counts = merged.ToLookup(p => (p.At.Year, p.At.Month));
        var times = merged.ConvertAll(p => p.Took).Order().ToList();
        return new PullStats(
            [.. Enumerable.Range(0, PullStats.MonthCount).Select(first.AddMonths).Select(month => (month, counts[(month.Year, month.Month)].Count()))],
            times.Count == 0 ? null : (times[(times.Count - 1) / 2] + times[times.Count / 2]) / 2,
            await into.CountAsync(p => p.State == PullState.Open, ct));
    }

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
            .Select(e => new { e.PullRequestId, e.UserId, e.Kind, e.CommitId, HasText = e.Text != "" }).ToListAsync(ct)).ToLookup(e => e.PullRequestId);

        // An approval is for what was there. Only where there is one, git has to be asked for the newest commit.
        var tips = new Dictionary<(int, string), string>();
        foreach (var repoId in pulls.Where(p => p.State == PullState.Open && entries[p.Id].Any(e => e.Kind == PullEventKind.Approved)).Select(p => p.RepositoryId).Distinct())
        {
            try
            {
                foreach (var branch in await reader.ListBranchesAsync(repos.PathOf(repoId), ct))
                {
                    tips[(repoId, branch.Name)] = branch.Tip;
                }
            }
            catch (Exception error) when (error is InvalidOperationException or IOException)
            {
                // One broken repository must not keep the home page away.
                logger.LogError(error, "The branches of repository {Id} cannot be read", repoId);
            }
        }

        return pulls.ConvertAll(pull =>
        {
            var head = pull.State == PullState.Open ? tips.GetValueOrDefault((pull.RepositoryId, pull.Source)) : pull.HeadId;
            var last = entries[pull.Id].Where(e => e.Kind != PullEventKind.Comment).GroupBy(e => e.UserId).Select(g => g.Last()).ToList();
            return new PullSummary(
                pull, entries[pull.Id].Count(e => e.HasText),
                last.Count(e => e.Kind == PullEventKind.Approved && (head is null || e.CommitId == head)), last.Count(e => e.Kind == PullEventKind.ChangesRequested));
        });
    }

    /// <summary>With its author and everything said about it, the oldest first.</summary>
    public Task<PullRequest?> FindAsync(int repoId, int number, CancellationToken ct = default) =>
        // In several statements: in one, the database would repeat all that was said for each of those who were called.
        db.PullRequests.AsNoTracking().AsSplitQuery().Include(p => p.Author).Include(p => p.Events.OrderBy(e => e.Id)).ThenInclude(e => e.User)
            .Include(p => p.Events).ThenInclude(e => e.DoneBy).Include(p => p.Calls.OrderBy(c => c.User.Username)).ThenInclude(c => c.User)
            .SingleOrDefaultAsync(p => p.RepositoryId == repoId && p.Number == number, ct);

    /// <summary>The number of the open one for these branches.</summary>
    public Task<int?> FindOpenAsync(int repoId, string source, string target, CancellationToken ct = default) =>
        db.PullRequests.Where(p => p.RepositoryId == repoId && p.State == PullState.Open && p.Source == source && p.Target == target)
            .Select(p => (int?)p.Number).SingleOrDefaultAsync(ct);

    /// <summary>The last word of each who reviewed it.</summary>
    public static IReadOnlyList<PullReview> ReviewsOf(PullRequest pull, string? head) =>
        [.. pull.Events.Where(e => e.Kind is PullEventKind.Approved or PullEventKind.ChangesRequested)
            .GroupBy(e => e.UserId).Select(g => g.Last())
            .Select(e => new PullReview(e.User, e.Kind == PullEventKind.Approved, e.CommitId!, IsOutdated: head is not null && e.CommitId != head))];

    // ---- Rights ----

    /// <summary>Whether the user may say something about it. Whoever may read the repository may.</summary>
    public static bool CanTalk(RepoAccess repo) => !repo.Repo.IsArchived;

    /// <summary>Whether the user may change its texts, close it and open it again.</summary>
    public static bool CanManage(User user, RepoAccess repo, PullRequest pull) =>
        !repo.Repo.IsArchived && (pull.AuthorId == user.Id || repo.Level >= RepoLevel.Write);

    public static bool CanDelete(User user, RepoAccess repo, PullEvent entry) =>
        !repo.Repo.IsArchived && entry.Kind == PullEventKind.Comment && (entry.UserId == user.Id || repo.Level == RepoLevel.Full);

    /// <summary>Whether the user may say that nothing is left to do about a comment on a line, or that something is.</summary>
    public static bool CanFinish(User user, RepoAccess repo, PullRequest pull, PullEvent root) =>
        CanTalk(repo) && (root.UserId == user.Id || CanManage(user, repo, pull));

    /// <summary>
    /// The same as for a push to the target, for the deletion of the source, and for a push to it. The demand is what the target's rule asks for,
    /// and null if it asks for nothing.
    /// </summary>
    public async Task<(bool CanMerge, bool CanDeleteSource, bool CanFix, PullDemand? Demand)> RightsAsync(
        User user, RepoAccess repo, PullRequest pull, BranchInfo? source, CancellationToken ct = default)
    {
        var rights = await access.BranchRightsAsync(user, repo, ct);
        var target = rights(pull.Target);
        return (target.CanMerge, source is { IsDefault: false } && rights(pull.Source) is { CanPush: true, CanForce: true }, source is not null && rights(pull.Source).CanPush,
            source is not null && target.Approvals is { } needed ? await JudgeAsync(repo.Repo, pull, source, needed, target.Checks ?? "", ct) : null);
    }

    /// <summary>
    /// Counts the approvals of what the source has now, by those who may write to the repository. Whoever pushed it does not
    /// count: otherwise one could merge one's own work through the pull request of somebody else. The same goes for the results of checks,
    /// where the one who opened the pull request does not count either. Owners and admins do, who could change the rule as well.
    /// </summary>
    private async Task<PullDemand> JudgeAsync(Repository repo, PullRequest pull, BranchInfo source, int needed, string checks, CancellationToken ct)
    {
        var owners = (await db.Users.Where(u => u.IsActive && (u.IsAdmin || u.Id == repo.OwnerId)).Select(u => u.Id).ToListAsync(ct)).ToHashSet();
        var writers = (await db.Users.Where(u => u.IsActive && (u.IsAdmin || u.Id == repo.OwnerId
                || db.RepositoryAccess.Any(a => a.RepositoryId == repo.Id && a.UserId == u.Id && a.Level == AccessLevel.Write)))
            .Select(u => u.Id).ToListAsync(ct)).ToHashSet();
        var name = BranchPrefix + source.Name;
        var pusher = await db.PushedRefs.Where(r => r.Push.RepositoryId == repo.Id && r.RefName == name && r.NewId == source.Tip)
            .OrderByDescending(r => r.Id).Select(r => (int?)r.Push.UserId).FirstOrDefaultAsync(ct);
        var words = ReviewsOf(pull, source.Tip).Where(r => writers.Contains(r.User.Id)).ToList();
        var names = checks.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var results = names.Length == 0 ? [] : await db.CommitChecks.Where(c => c.RepositoryId == repo.Id && c.CommitId == source.Tip && names.Contains(c.Name))
            .ToDictionaryAsync(c => c.Name, c => new { c.State, c.UserId }, ct);
        return new PullDemand(
            needed, words.Count(r => r is { IsApproval: true, IsOutdated: false } && r.User.Id != pusher),
            [.. words.Where(r => !r.IsApproval).Select(r => r.User.Username)],
            [.. names.Select(Look)]);

        PullCheck Look(string name)
        {
            if (!results.TryGetValue(name, out var result))
            {
                return new PullCheck(name, State: null, IsOwn: false);
            }

            var counts = owners.Contains(result.UserId) || (writers.Contains(result.UserId) && result.UserId != pusher && result.UserId != pull.AuthorId);
            return new PullCheck(name, counts ? result.State : null, IsOwn: !counts);
        }
    }

    // ---- Changing ----

    /// <summary>The branches must be from the list of the repository.</summary>
    public async Task<(OpResult Result, int Number)> OpenAsync(
        User user, RepoAccess repo, string repoPath, BranchInfo source, BranchInfo target, string? title, string? description, CancellationToken ct = default, string? agent = null,
        IReadOnlyCollection<string>? reviewers = null)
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
                Agent = agent,
                CreatedAt = time.GetUtcNow(),
            };
            db.Add(pull);
            try
            {
                await db.SaveChangesAsync(ct);
                await SetReviewersAsync(repo, pull, reviewers ?? []);
                await CallAsync(user.Id, repo.Repo.Id, pull.Id, eventId: 0, text, agent);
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

    /// <summary>Chooses who is asked to review it, in the place of those who were.</summary>
    /// <param name="usernames">Whoever may not read the repository, and the author, are left out.</param>
    public async Task<OpResult> AskAsync(User user, RepoAccess repo, PullRequest pull, IReadOnlyCollection<string> usernames)
    {
        if (!CanManage(user, repo, pull))
        {
            return OpResult.Forbidden;
        }

        if (pull.State != PullState.Open)
        {
            return OpResult.Invalid("Bu PR artık açık değil.");
        }

        await SetReviewersAsync(repo, pull, usernames);
        return OpResult.Ok;
    }

    private async Task SetReviewersAsync(RepoAccess repo, PullRequest pull, IReadOnlyCollection<string> usernames)
    {
        List<int> ids = usernames.Count == 0 ? []
            : [.. (await access.ListReadersAsync(repo.Repo)).Where(u => u.Id != pull.AuthorId && usernames.Contains(u.Username)).Select(u => u.Id)];
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.PullCalls.Where(c => c.PullRequestId == pull.Id && c.IsReviewer && !ids.Contains(c.UserId)).ExecuteUpdateAsync(set => set.SetProperty(c => c.IsReviewer, false));
        foreach (var id in ids)
        {
            await db.Database.ExecuteSqlAsync($"INSERT INTO PullCalls (PullRequestId, UserId, IsReviewer) VALUES ({pull.Id}, {id}, 1) ON CONFLICT (PullRequestId, UserId) DO UPDATE SET IsReviewer = 1");
        }

        await transaction.CommitAsync();
    }

    /// <summary>Calls everybody whose name follows an "@" in a text and who may read the repository.</summary>
    private async Task CallAsync(int userId, int repoId, int pullId, int eventId, string text, string? agent)
    {
        if (!text.Contains('@') || await db.Repositories.AsNoTracking().SingleOrDefaultAsync(r => r.Id == repoId) is not { } repo)
        {
            return;
        }

        // Whoever writes an own name calls nobody. An agent may call the one it works for.
        var known = (await access.ListReadersAsync(repo)).Where(u => u.Id != userId || agent is not null).ToDictionary(u => u.Username, u => u.Id, StringComparer.Ordinal);
        var named = new HashSet<int>();
        Markdown.ToHtml(text, _ => null, _ => null, name => known.TryGetValue(name, out var id) && (named.Add(id) || true));
        await using var transaction = await db.Database.BeginTransactionAsync();
        foreach (var id in named)
        {
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO PullCalls (PullRequestId, UserId, IsReviewer, NamedIn) VALUES ({pullId}, {id}, 0, {eventId}) ON CONFLICT (PullRequestId, UserId) DO UPDATE SET NamedIn = excluded.NamedIn");
        }

        await transaction.CommitAsync();
    }

    /// <summary>A comment, or a review of what the source has at this moment.</summary>
    /// <param name="seen">The last commit of the source on the page the user saw.</param>
    /// <param name="agent">The name of the agent that writes it for the user. None may review: that is up to people.</param>
    public async Task<OpResult> SayAsync(
        User user, RepoAccess repo, PullRequest pull, PullEventKind kind, string? text, BranchInfo? source, string? seen, string? agent = null)
    {
        if (!CanTalk(repo))
        {
            return OpResult.Forbidden;
        }

        var clean = CleanText(text);
        var isReview = kind is PullEventKind.Approved or PullEventKind.ChangesRequested;
        if (!isReview && kind != PullEventKind.Comment || isReview && agent is not null)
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

        return CheckText(clean, canBeEmpty: true)
            ?? await AddAsync(new PullEvent { PullRequestId = pull.Id, UserId = user.Id, Kind = kind, Text = clean, Agent = agent, CommitId = isReview ? source!.Tip : null }, repo.Repo.Id, isLimited: true);
    }

    /// <summary>A comment on one line of the changes.</summary>
    /// <param name="files">What the pull request changes at this moment.</param>
    /// <param name="hasMoved">The user saw other commits than those.</param>
    public async Task<(OpResult Result, int Id)> SayOnLineAsync(
        User user, RepoAccess repo, PullRequest pull, IReadOnlyList<FileDiff> files, BranchInfo? source, bool hasMoved, string? path, bool? isOld, int line, string? text,
        string? agent = null, ProposedFix? fix = null)
    {
        if (!CanTalk(repo))
        {
            return (OpResult.Forbidden, 0);
        }

        if (pull.State != PullState.Open || source is null)
        {
            return (OpResult.Invalid("Bu PR artık açık değil."), 0);
        }

        if (hasMoved)
        {
            // The number may stand for another line now.
            return (OpResult.Invalid("Siz bakarken bu PR'a yeni commit geldi. Son hâline bakıp yeniden deneyin."), 0);
        }

        if (isOld is not { } side || files.FirstOrDefault(f => f.Path == path) is not { } file || LineTalk.FindLine(file, side, line) is not { } index)
        {
            return (OpResult.Invalid("Bu satır artık değişiklikler arasında yok."), 0);
        }

        var clean = CleanText(text);
        if (CheckText(clean) is { } problem)
        {
            return (problem, 0);
        }

        var entry = new PullEvent
        {
            PullRequestId = pull.Id, UserId = user.Id, Kind = PullEventKind.Comment, Text = clean, Agent = agent, CommitId = source.Tip,
            Path = file.Path, IsOld = side, Line = line, Quote = LineTalk.Quote(file, index),
        };
        if (fix is not null && await ProposeAsync(entry, file, fix) is { } objection)
        {
            return (objection, 0);
        }

        return (await AddAsync(entry, repo.Repo.Id, isLimited: true), entry.Id);
    }

    /// <summary>Adds the proposal to a comment, if it can be told which lines of the source's file it is about.</summary>
    private async Task<OpResult?> ProposeAsync(PullEvent entry, FileDiff file, ProposedFix fix)
    {
        var count = (long)entry.Line!.Value - fix.FirstLine + 1;
        if (entry.IsOld || count is < 1 or > MaxFixLines || LineTalk.FindLine(file, isOld: false, fix.FirstLine) is not { } first)
        {
            return OpResult.Invalid($"Öneri, değişiklikten sonraki 1-{MaxFixLines} ardışık satır için olabilir.");
        }

        // Spaces at the beginning and empty lines belong to it.
        var text = string.Concat(fix.Text.ReplaceLineEndings("\n").Where(c => !char.IsControl(c) || c is '\n' or '\t'));
        text = text.Length == 0 || text.EndsWith('\n') ? text : text + "\n";
        if (text.Length > MaxTextLength)
        {
            return OpResult.Invalid($"Öneri en fazla {MaxTextLength} karakter olabilir.");
        }

        if (await fixer.ReadAsync(fix.RepoPath, entry.CommitId!, entry.Path!) is not { } lines || LineTalk.FindIn(lines, file, fix.FirstLine, (int)count) is not { } start)
        {
            return OpResult.Invalid("Bu satırların branch'teki yeri belli değil, bu yüzden öneri yapılamıyor. Yorum yazılabilir.");
        }

        if (string.Concat(lines.Skip(start - 1).Take((int)count).Select(line => line + "\n")) == text)
        {
            return OpResult.Invalid("Öneri satırları olduğu gibi bırakıyor.");
        }

        (entry.Fix, entry.FixLines, entry.FixStart) = (text, (int)count, start);
        entry.Quote = LineTalk.Quote(file, LineTalk.FindLine(file, isOld: false, entry.Line.Value)!.Value, first);
        return null;
    }

    /// <summary>Makes a commit on the source of what a comment proposes. That is a push, and needs the right to it.</summary>
    public async Task<OpResult> FixAsync(User user, RepoAccess repo, string repoPath, PullRequest pull, BranchInfo? source, int id)
    {
        if (pull.Events.Find(e => e.Id == id && e.Fix is not null) is not { } entry)
        {
            return OpResult.NotFound;
        }

        if (pull.State != PullState.Open || source is null)
        {
            return OpResult.Invalid("Bu PR artık açık değil.");
        }

        if (!(await RightsAsync(user, repo, pull, source)).CanFix)
        {
            return OpResult.Forbidden;
        }

        if (entry.FixedBy is not null)
        {
            return OpResult.Invalid("Bu öneri zaten uygulandı.");
        }

        var me = PersonOf(user.Username);
        var message = $"Apply suggestion to {entry.Path} (#{pull.Number})\n";
        if (entry.Agent is { } agent && string.Concat(agent.Where(c => c is not ('<' or '>') && !char.IsControl(c))).Trim() is { Length: > 0 } name)
        {
            message = CoAuthors.AddTo(message, [$"{name} <{entry.User.Username}+agent@justgitnet.invalid>"]);
        }
        else if (entry.UserId != user.Id)
        {
            message = CoAuthors.AddTo(message, [$"{entry.User.Username} <{PersonOf(entry.User.Username).Email}>"]);
        }

        await using var objects = await TemporaryObjects.CreateAsync(repoPath, logger, CancellationToken.None);
        var commit = await fixer.CommitAsync(repoPath, source.Tip, entry.CommitId!, entry.Path!, entry.FixStart, entry.FixLines, entry.Fix!, message, me, me, objectFolder: objects.Folder);
        if (commit is null || commit == source.Tip)
        {
            return OpResult.Invalid(commit is null ? "Bu satırlar sonra değişmiş, bu yüzden öneri uygulanamıyor." : "Bu düzeltme branch'te zaten var.");
        }

        // The words of an agent have not come through a push, where they would have been looked at.
        if (await scanner.ScanAsync(repoPath, objects.Folder, [commit]) is var scan && (scan.IsCut || scan.Findings.Count > 0))
        {
            return OpResult.Invalid(scan.Findings.Count > 0 ? "Öneride şifre ya da anahtar var, bu yüzden uygulanmadı." : SecretScanner.NoTime);
        }

        objects.Keep(repoPath);

        var change = new RefCommand(source.Tip, commit, BranchPrefix + source.Name);
        if (!await pushes.ChangeAsync(user, repo.Repo.Id, repoPath, change, pullNumber: pull.Number))
        {
            return OpResult.Invalid($"{source.Name} branch'i bu sırada değişti, bu yüzden öneri uygulanmadı. Yeniden deneyin.");
        }

        int? by = user.Id;
        await db.PullEvents.Where(e => e.Id == id).ExecuteUpdateAsync(set => set.SetProperty(e => e.FixedBy, commit).SetProperty(e => e.DoneById, by));
        var now = time.GetUtcNow();
        await db.Repositories.Where(r => r.Id == repo.Repo.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.LastPushAt, now));
        await SettleAsync(user, repo.Repo.Id, repoPath, [change]);
        return OpResult.Ok;
    }

    /// <summary>Merges the target into the source with the user's answer to each conflict. That is a push to the source, and needs the right to it.</summary>
    /// <param name="seenSource">Where the source was on the page the user saw.</param>
    public async Task<OpResult> SolveAsync(
        User user, RepoAccess repo, string repoPath, PullRequest pull, BranchInfo source, BranchInfo target, string? seenSource, string? seenTarget, IReadOnlyList<ConflictPick> picks)
    {
        if (!(await RightsAsync(user, repo, pull, source)).CanFix)
        {
            return OpResult.Forbidden;
        }

        if (pull.State != PullState.Open)
        {
            return OpResult.Invalid("Bu PR artık açık değil.");
        }

        if (seenSource != source.Tip || seenTarget != target.Tip)
        {
            return OpResult.Invalid("Siz bakarken branch'lerden birine yeni commit geldi. Conflict'lere yeniden bakın.");
        }

        if (await solver.FindAsync(repoPath, target.Tip, source.Tip) is not { } files)
        {
            return OpResult.Invalid("Burada çözülecek bir conflict yok.");
        }

        var conflicts = files.SelectMany(file => file.Conflicts).ToList();
        if (picks.Count != conflicts.Count || picks.Any(pick => pick.Choice is not ("target" or "source" or "both" or "own")))
        {
            return OpResult.Invalid("Her conflict için bir seçim yapın.");
        }

        if (picks.Sum(pick => (long)pick.Own.Length) > TreeEditor.MaxLength)
        {
            return OpResult.Invalid("Yazdıklarınız burada kaydedilemeyecek kadar uzun.");
        }

        await using var objects = await TemporaryObjects.CreateAsync(repoPath, logger, CancellationToken.None);
        var tree = await solver.SolveAsync(repoPath, target.Tip, source.Tip, [.. picks.Zip(conflicts, AnswerOf)], objectFolder: objects.Folder);
        if (tree is null)
        {
            return OpResult.Invalid("Conflict'ler bu sırada değişti. Yeniden bakın.");
        }

        var me = PersonOf(user.Username);
        var commit = await merger.CommitAsync(repoPath, tree, [source.Tip, target.Tip], $"Merge branch '{target.Name}' into {source.Name} (#{pull.Number})\n", me, me, objectFolder: objects.Folder);
        if (await scanner.ScanAsync(repoPath, objects.Folder, [commit]) is var scan && (scan.IsCut || scan.Findings.Count > 0))
        {
            return OpResult.Invalid(scan.Findings.Count > 0 ? "Yazdıklarınızda şifre ya da anahtar var, bu yüzden kaydedilmedi." : SecretScanner.NoTime);
        }

        objects.Keep(repoPath);

        var change = new RefCommand(source.Tip, commit, BranchPrefix + source.Name);
        if (!await pushes.ChangeAsync(user, repo.Repo.Id, repoPath, change, pullNumber: pull.Number))
        {
            return OpResult.Invalid($"{source.Name} branch'i bu sırada değişti, bu yüzden kaydedilmedi. Yeniden deneyin.");
        }

        var now = time.GetUtcNow();
        await db.Repositories.Where(r => r.Id == repo.Repo.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.LastPushAt, now));
        await SettleAsync(user, repo.Repo.Id, repoPath, [change]);
        return OpResult.Ok;
    }

    private static string AnswerOf(ConflictPick pick, ConflictSides sides)
    {
        if (pick.Choice != "own")
        {
            return pick.Choice switch { "target" => sides.Target, "source" => sides.Source, _ => sides.Both };
        }

        // What follows begins on a line of its own, and the file keeps its kind of line breaks.
        var text = pick.Own.Length == 0 || pick.Own.EndsWith('\n') ? pick.Own : pick.Own + "\n";
        return TreeEditor.FromText(sides.Both.Contains("\r\n", StringComparison.Ordinal) ? text.Replace("\n", "\r\n", StringComparison.Ordinal) : text);
    }

    /// <summary>For commits made on a page. The address leads nowhere: the real one of the user is nobody's business.</summary>
    public static Person PersonOf(string username) => new(username, $"{username}@justgitnet.invalid");

    /// <summary>An answer to a comment on a line.</summary>
    public async Task<OpResult> AnswerAsync(User user, RepoAccess repo, PullRequest pull, int id, string? text, string? agent = null)
    {
        if (!CanTalk(repo))
        {
            return OpResult.Forbidden;
        }

        if (!pull.Events.Exists(e => e.Id == id && e.Path is not null))
        {
            return OpResult.NotFound;
        }

        var clean = CleanText(text);
        if (CheckText(clean) is { } problem)
        {
            return problem;
        }

        try
        {
            return await AddAsync(
                new PullEvent { PullRequestId = pull.Id, UserId = user.Id, Kind = PullEventKind.Comment, Text = clean, Agent = agent, ReplyToId = id }, repo.Repo.Id, isLimited: true);
        }
        catch (DbUpdateException)
        {
            return OpResult.Invalid("Yanıtladığınız yorum bu sırada silindi.");
        }
    }

    public async Task<OpResult> FinishAsync(User user, RepoAccess repo, PullRequest pull, int id, bool isDone)
    {
        if (pull.Events.Find(e => e.Id == id && e.Path is not null) is not { } root)
        {
            return OpResult.NotFound;
        }

        if (!CanFinish(user, repo, pull, root))
        {
            return OpResult.Forbidden;
        }

        int? by = isDone ? user.Id : null;
        await db.PullEvents.Where(e => e.Id == id).ExecuteUpdateAsync(set => set.SetProperty(e => e.DoneById, by));
        return OpResult.Ok;
    }

    private static OpResult? CheckText(string text, bool canBeEmpty = false) =>
        text.Length == 0 && !canBeEmpty ? OpResult.Invalid("Yorum boş olamaz.")
        : text.Length > MaxTextLength ? OpResult.Invalid($"Yorum en fazla {MaxTextLength} karakter olabilir.")
        : null;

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

        // Of others who have answered, the words would hang in the air.
        return await db.PullEvents.Where(e => e.Id == id && !db.PullEvents.Any(answer => answer.ReplyToId == id)).ExecuteDeleteAsync() > 0
            ? OpResult.Ok
            : OpResult.Invalid("Bu yoruma yanıt verilmiş, bu yüzden silinemez.");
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

        await AddAsync(new PullEvent { PullRequestId = pull.Id, UserId = user.Id, Kind = PullEventKind.Reopened }, pull.RepositoryId);
        events.AnnouncePull(user, pull.RepositoryId, pull.Number, "reopened");
        return OpResult.Ok;
    }

    /// <summary>Merges it, if there is no conflict and the source is still what the user saw.</summary>
    public async Task<OpResult> MergeAsync(
        User user, RepoAccess repo, string repoPath, PullRequest pull, BranchInfo? source, BranchInfo? target, string? seen, bool squash, bool deleteSource)
    {
        var (canMerge, canDeleteSource, _, demand) = await RightsAsync(user, repo, pull, source);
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

        if (demand is { IsMet: false })
        {
            return OpResult.Invalid(demand.Problem);
        }

        if (await reader.CountMissingAsync(repoPath, source.Tip, target.Tip) is not > 0)
        {
            return OpResult.Invalid("Merge edilecek bir şey yok.");
        }

        var me = PersonOf(user.Username);
        var message = squash
            ? $"{pull.Title} (#{pull.Number})\n{(pull.Description.Length > 0 ? $"\n{CoAuthors.Quote(pull.Description)}\n" : "")}"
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

        // The target cannot move unseen, since git compares it; the source and the pull request itself can.
        if ((await reader.ListBranchesAsync(repoPath)).FirstOrDefault(b => b.Name == source.Name)?.Tip != source.Tip)
        {
            return OpResult.Invalid("Siz bakarken bu PR'a yeni commit geldi. Son hâline bakıp yeniden deneyin.");
        }

        if (!await db.PullRequests.AnyAsync(p => p.Id == pull.Id && p.State == PullState.Open))
        {
            return OpResult.Invalid("Bu PR artık açık değil.");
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
        // Closed in the moment in which it was merged, it is merged all the same: the commits are in the target.
        var isDone = mergeId is not null;
        var changed = await db.PullRequests.Where(p => p.Id == pull.Id && (p.State == PullState.Open || isDone && p.State == PullState.Closed)).ExecuteUpdateAsync(set => set
            .SetProperty(p => p.State, state).SetProperty(p => p.EndedAt, now)
            .SetProperty(p => p.BaseId, baseId).SetProperty(p => p.HeadId, headId).SetProperty(p => p.MergeId, mergeId));
        if (changed == 0)
        {
            return false;
        }

        await AddAsync(new PullEvent { PullRequestId = pull.Id, UserId = user.Id, Kind = state == PullState.Merged ? PullEventKind.Merged : PullEventKind.Closed }, pull.RepositoryId);
        events.AnnouncePull(user, pull.RepositoryId, pull.Number, "closed");
        return true;
    }

    /// <param name="isLimited">For what people and agents write, of which there can be only so much.</param>
    private async Task<OpResult> AddAsync(PullEvent entry, int repoId, bool isLimited = false)
    {
        // The write lock taken here keeps the count true until the entry is saved.
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            if (isLimited && (await db.PullEvents.CountAsync(e => e.PullRequestId == entry.PullRequestId) >= MaxEvents
                || (entry.Agent is not null && await db.PullEvents.CountAsync(e => e.PullRequestId == entry.PullRequestId && e.Agent != null) >= MaxAgentEvents)))
            {
                return OpResult.Invalid("Bu PR'a daha fazla yorum yazılamaz.");
            }

            entry.At = time.GetUtcNow();
            db.Add(entry);
            try
            {
                await db.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            finally
            {
                db.Entry(entry).State = EntityState.Detached;
            }
        }

        if (entry.Text.Length > 0)
        {
            await CallAsync(entry.UserId, repoId, entry.PullRequestId, entry.Id, entry.Text, entry.Agent);
        }

        return OpResult.Ok;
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
