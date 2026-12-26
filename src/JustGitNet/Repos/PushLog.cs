using System.Data.Common;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Outside;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Repos;

/// <summary>What a push is about to change. The old commits already have a ref that keeps them.</summary>
public sealed record PendingPush(IReadOnlyList<RefCommand> Commands, IReadOnlyDictionary<RefCommand, string> Kept, bool IsUnchecked);

/// <summary>What can be done about a change in the list, and whether its new commit still has a page.</summary>
public sealed record LoggedRef(PushedRef Ref, bool CanUndo, bool CanRescue, bool HasPage);

public sealed record LoggedPush(Push Push, IReadOnlyList<LoggedRef> Refs);

public sealed record RecentPush(int RepositoryId, string Username, DateTimeOffset PushedAt, bool IsUndo, PushedRef First, int RefCount);

public sealed record PushPage(IReadOnlyList<LoggedPush> Items, bool HasNext);

/// <summary>
/// Remembers who pushed what and when, and keeps what a force push or a deletion took off a branch, so that it can be undone.
/// git deletes commits that no ref leads to; therefore they get a ref of their own, which clients neither see nor reach.
/// </summary>
public sealed class PushLog(AppDbContext db, AccessService access, GitRunner git, PushEvents events, TimeProvider time, ILogger<PushLog> logger)
{
    /// <summary>Everything below it is hidden from clients.</summary>
    public const string HiddenPrefix = "refs/justgitnet";

    public const int KeptDays = 90;

    /// <summary>A push of more refs is recorded with the first ones and the number of the others, which cannot be undone.</summary>
    public const int MaxRefs = 200;

    private const string BranchPrefix = "refs/heads/";
    private const int PageSize = 30;

    // ---- A push from a client ----

    /// <summary>
    /// Call it before git takes the push. Afterwards would be too late: git cleans up at the end of a push, and that would
    /// already include the old commits.
    /// </summary>
    public async Task<PendingPush> PrepareAsync(string repoPath, IReadOnlyList<RefCommand> commands, bool isUnchecked, CancellationToken ct = default)
    {
        var moved = commands.Take(MaxRefs).Where(c => !c.IsCreate && c.RefName.StartsWith("refs/", StringComparison.Ordinal)).ToList();
        var objects = await LookUpAsync(repoPath, moved.Select(c => c.RefName), ct);

        // git refuses a command whose old id is not the current one.
        var kept = await KeepAsync(repoPath, [.. moved.Where(c => objects.GetValueOrDefault(c.RefName)?.Id == c.OldId)], ct);
        return new PendingPush(commands, kept, isUnchecked);
    }

    /// <summary>
    /// Call it when git has ended, however it did. The push has landed or not by then, so nothing here may make it fail.
    /// Returns what has landed.
    /// </summary>
    public async Task<IReadOnlyList<RefCommand>> SettleAsync(User user, int repoId, string repoPath, PendingPush pending, IReadOnlySet<string>? landedRefs, string? agent = null, string? syncedFrom = null)
    {
        IReadOnlyList<RefCommand> landed = [.. pending.Commands.Where(c => landedRefs?.Contains(c.RefName) == true)];
        try
        {
            if (landedRefs is null)
            {
                landed = await GuessLandedAsync(repoPath, pending.Commands);
            }

            var changes = new List<PushedRef>();
            foreach (var command in landed.Take(MaxRefs))
            {
                changes.Add(await DescribeAsync(repoPath, command, pending.Kept.GetValueOrDefault(command)));
            }

            var needed = changes.Select(c => c.KeptAs).ToHashSet();
            await DropAsync(repoPath, pending.Kept.Values.Where(name => !needed.Contains(name)));
            if (landed.Count > 0)
            {
                await SaveAsync(user, repoId, changes, landed.Count - changes.Count, isUndo: false, pending.IsUnchecked, agent: agent, syncedFrom: syncedFrom);
                await ForgetOldAsync(repoId, repoPath);
            }
        }
        catch (Exception error) when (error is DbException or DbUpdateException or InvalidOperationException or IOException)
        {
            logger.LogError(error, "A push to repository {Id} by {User} was not recorded completely", repoId, user.Username);
        }

        return landed;
    }

    /// <summary>For a client that did not ask git for a report, which no version of git does.</summary>
    private async Task<List<RefCommand>> GuessLandedAsync(string repoPath, IReadOnlyList<RefCommand> commands)
    {
        var objects = await LookUpAsync(repoPath, commands.Select(c => c.RefName));
        return [.. commands.Where(c => objects.GetValueOrDefault(c.RefName)?.Id == (c.IsDelete ? null : c.NewId))];
    }

    private async Task<PushedRef> DescribeAsync(string repoPath, RefCommand command, string? keptAs)
    {
        var change = new PushedRef
        {
            RefName = command.RefName,
            OldId = command.IsCreate ? null : command.OldId,
            NewId = command.IsDelete ? null : command.NewId,
            Change = command.IsDelete ? RefChange.Deleted : command.IsCreate ? RefChange.Created : RefChange.Rewritten,
        };
        if (command.IsCreate)
        {
            return change;
        }

        change.KeptAs = keptAs;
        if (command.IsDelete)
        {
            var gone = await git.RunAsync(["--git-dir", repoPath, "rev-list", "--count", command.OldId, "--not", "--branches", "--tags", "--"]);
            change.Lost = gone.ExitCode == 0 ? int.Parse(gone.Output) : null;
            return change;
        }

        // It fails for a tag on something else than a commit. That is a replacement in any case.
        var counts = await git.RunAsync(["--git-dir", repoPath, "rev-list", "--left-right", "--count", $"{command.OldId}...{command.NewId}", "--"]);
        if (counts.ExitCode == 0 && counts.Output.Split('\t') is [var lost, var added])
        {
            (change.Lost, change.Added) = (int.Parse(lost), int.Parse(added));
            if (change.Lost == 0 && command.RefName.StartsWith(BranchPrefix, StringComparison.Ordinal))
            {
                (change.Change, change.KeptAs) = (RefChange.Updated, null);
            }
        }

        return change;
    }

    private async Task SaveAsync(User user, int repoId, List<PushedRef> changes, int moreRefs, bool isUndo, bool isUnchecked = false, int? pullNumber = null, string? agent = null, string? syncedFrom = null)
    {
        var push = new Push
        {
            RepositoryId = repoId,
            UserId = user.Id,
            PushedAt = time.GetUtcNow(),
            MoreRefs = moreRefs,
            IsUndo = isUndo,
            IsUnchecked = isUnchecked,
            PullNumber = pullNumber,
            Agent = agent,
            SyncedFrom = syncedFrom,
            Refs = changes,
        };
        db.Add(push);
        try
        {
            await db.SaveChangesAsync();
        }
        finally
        {
            db.Entry(push).State = EntityState.Detached;
            changes.ForEach(change => db.Entry(change).State = EntityState.Detached);
        }
    }

    // ---- Undoing ----

    /// <summary>Puts a branch or tag back to where it was, as long as nobody has moved it since.</summary>
    public async Task<OpResult> UndoAsync(User user, RepoAccess repo, string repoPath, int refId)
    {
        if (await FindKeptAsync(repo, refId) is not { } change)
        {
            return OpResult.NotFound;
        }

        var isBranch = change.RefName.StartsWith(BranchPrefix, StringComparison.Ordinal);
        if (!await MayPushAsync(user, repo, change.RefName, needsForce: isBranch && change.NewId is not null))
        {
            return OpResult.Forbidden;
        }

        return await ChangeAsync(user, repo.Repo.Id, repoPath, CommandFor(change.RefName, change.NewId, change.OldId!), isUndo: true)
            ? OpResult.Ok
            : OpResult.Invalid("Bu değişiklikten sonra branch ya da tag yeniden değişmiş. Üzerine yazmamak için geri alınmadı.");
    }

    /// <summary>Opens a new branch on what was taken off one. Always possible, because it changes nothing else.</summary>
    public async Task<OpResult> RescueAsync(User user, RepoAccess repo, string repoPath, int refId)
    {
        if (await FindKeptAsync(repo, refId) is not { } change || !change.RefName.StartsWith(BranchPrefix, StringComparison.Ordinal))
        {
            return OpResult.NotFound;
        }

        var name = RescueNameOf(change);
        if (!await MayPushAsync(user, repo, BranchPrefix + name, needsForce: false))
        {
            return OpResult.Forbidden;
        }

        return await ChangeAsync(user, repo.Repo.Id, repoPath, CommandFor(BranchPrefix + name, null, change.OldId!), isUndo: true)
            ? OpResult.Ok
            : OpResult.Invalid($"{name} adında bir branch zaten var.");
    }

    public static string RescueNameOf(PushedRef change) => $"{change.RefName[BranchPrefix.Length..]}-kurtarilan-{change.OldId![..7]}";

    private Task<PushedRef?> FindKeptAsync(RepoAccess repo, int refId) =>
        db.PushedRefs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == refId && r.KeptAs != null && r.Push.RepositoryId == repo.Repo.Id);

    private async Task<bool> MayPushAsync(User user, RepoAccess repo, string refName, bool needsForce)
    {
        if (repo.Level < RepoLevel.Write || repo.Repo.IsArchived || !refName.StartsWith(BranchPrefix, StringComparison.Ordinal))
        {
            return repo.Level >= RepoLevel.Write && !repo.Repo.IsArchived;
        }

        var rights = (await access.BranchRightsAsync(user, repo))(refName[BranchPrefix.Length..]);
        return rights.CanPush && (rights.CanForce || !needsForce);
    }

    private static RefCommand CommandFor(string refName, string? from, string to) => new(from ?? new string('0', to.Length), to, refName);

    /// <summary>
    /// Changes one ref for a button of the page, and records it like a push. Whoever calls it has checked that the user may.
    /// False if the ref is not where it is expected; then nothing has happened.
    /// </summary>
    public async Task<bool> ChangeAsync(User user, int repoId, string repoPath, RefCommand command, bool isUndo = false, int? pullNumber = null)
    {
        var kept = command.IsCreate ? new Dictionary<RefCommand, string>() : await KeepAsync(repoPath, [command]);
        string[] change = command.IsDelete ? ["-d", command.RefName] : [command.RefName, command.NewId];
        var moved = await git.RunAsync(["--git-dir", repoPath, "update-ref", "--no-deref", .. change, command.OldId]);
        if (moved.ExitCode != 0)
        {
            await DropAsync(repoPath, kept.Values);
            return false;
        }

        var described = await DescribeAsync(repoPath, command, kept.GetValueOrDefault(command));
        await DropAsync(repoPath, described.KeptAs is null ? kept.Values : []);
        await SaveAsync(user, repoId, [described], moreRefs: 0, isUndo, pullNumber: pullNumber);
        events.Announce(user, repoId, [command]);
        logger.LogInformation("{User} changed {Ref} of repository {Id} to {Commit} on a page", user.Username, command.RefName, repoId, command.NewId);
        return true;
    }

    // ---- The list ----

    /// <summary>Newest first. Pages start at 1.</summary>
    public async Task<PushPage> ListAsync(User user, RepoAccess repo, string repoPath, int page, CancellationToken ct = default)
    {
        var id = repo.Repo.Id;
        var pushes = await db.Pushes.AsNoTracking().Include(p => p.User).Include(p => p.Refs.OrderBy(r => r.Id))
            .Where(p => p.RepositoryId == id).OrderByDescending(p => p.Id)
            .Skip((int)Math.Min((page - 1L) * PageSize, int.MaxValue)).Take(PageSize + 1).ToListAsync(ct);
        var shown = pushes.Take(PageSize).ToList();
        var refs = shown.SelectMany(p => p.Refs).ToList();

        // One question to git for the whole page, and one more about what no branch leads to.
        var objects = await LookUpAsync(repoPath, refs.SelectMany(r => new[] { r.RefName, r.KeptAs, r.OldId, r.NewId }).OfType<string>(), ct);
        var commits = refs.SelectMany(r => new[] { r.OldId, r.NewId }).OfType<string>().Distinct().Where(c => objects.GetValueOrDefault(c)?.Type == "commit").ToList();
        var lost = new HashSet<string>(StringComparer.Ordinal);
        if (commits.Count > 0)
        {
            var result = await git.RunAsync(
                ["--git-dir", repoPath, "rev-list", "--stdin", "--not", "--branches", "--tags"], ct, input: string.Concat(commits.Select(c => c + "\n")));
            lost.UnionWith(result.ExitCode == 0 ? result.Output.Split('\n') : commits);
        }

        var rights = await access.BranchRightsAsync(user, repo, ct);
        return new PushPage([.. shown.Select(p => new LoggedPush(p, [.. p.Refs.Select(Judge)]))], pushes.Count > PageSize);

        LoggedRef Judge(PushedRef change)
        {
            var hasPage = change.NewId is not null && commits.Contains(change.NewId) && !lost.Contains(change.NewId);
            if (change.KeptAs is null || !objects.ContainsKey(change.KeptAs) || repo.Level < RepoLevel.Write || repo.Repo.IsArchived)
            {
                return new LoggedRef(change, CanUndo: false, CanRescue: false, hasPage);
            }

            var isBranch = change.RefName.StartsWith(BranchPrefix, StringComparison.Ordinal);
            var (canPush, canForce) = isBranch ? rights(change.RefName[BranchPrefix.Length..]) : new BranchRights(CanPush: true, CanForce: true);
            var isUntouched = objects.GetValueOrDefault(change.RefName)?.Id == change.NewId;
            var canUndo = isUntouched && canPush && (canForce || change.NewId is null);
            return new LoggedRef(
                change, canUndo, !canUndo && isBranch && lost.Contains(change.OldId!) && rights(RescueNameOf(change)).CanPush, hasPage);
        }
    }

    /// <summary>The newest pushes to any of these repositories, newest first. Of each only the first ref comes along, and the number of all.</summary>
    public async Task<IReadOnlyList<RecentPush>> ListRecentAsync(IReadOnlyCollection<int> repoIds, int count, CancellationToken ct = default) =>
        await db.Pushes.AsNoTracking()
            .Where(p => repoIds.Contains(p.RepositoryId) && p.Refs.Count > 0)
            .OrderByDescending(p => p.Id)
            .Take(count)
            .Select(p => new RecentPush(p.RepositoryId, p.User.Username, p.PushedAt, p.IsUndo, p.Refs.OrderBy(r => r.Id).First(), p.Refs.Count + p.MoreRefs))
            .ToListAsync(ct);

    // ---- git ----

    private sealed record GitObject(string Id, string Type);

    /// <summary>What the refs and ids stand for now. Those that do not exist are left out.</summary>
    private async Task<Dictionary<string, GitObject>> LookUpAsync(string repoPath, IEnumerable<string> names, CancellationToken ct = default)
    {
        var asked = names.Distinct(StringComparer.Ordinal).ToList();
        if (asked.Count == 0)
        {
            return [];
        }

        // The names go through the input, where git takes none of them for an option, and in any number.
        var result = await git.RunAsync(["--git-dir", repoPath, "cat-file", "--batch-check=%(objectname) %(objecttype)"], ct, input: string.Concat(asked.Select(n => n + "\n")));
        var lines = result.Output.Split('\n');
        if (result.ExitCode != 0 || lines.Length != asked.Count + 1)
        {
            throw new InvalidOperationException($"git cat-file failed: {result.Error.Trim()}");
        }

        var found = new Dictionary<string, GitObject>(StringComparer.Ordinal);
        for (var i = 0; i < asked.Count; i++)
        {
            if (lines[i].Split(' ') is [{ Length: 40 or 64 } id, "commit" or "tag" or "tree" or "blob"] parts && id.All(char.IsAsciiHexDigitLower))
            {
                found[asked[i]] = new GitObject(id, parts[1]);
            }
        }

        return found;
    }

    private async Task<Dictionary<RefCommand, string>> KeepAsync(string repoPath, IReadOnlyList<RefCommand> commands, CancellationToken ct = default)
    {
        var folder = $"{HiddenPrefix}/kept/{Guid.NewGuid():N}";
        var kept = commands.Index().ToDictionary(item => item.Item, item => $"{folder}/{item.Index}");
        await UpdateRefsAsync(repoPath, kept.Select(item => $"create {item.Value} {item.Key.OldId}\n"), ct);
        return kept;
    }

    private Task DropAsync(string repoPath, IEnumerable<string> names) => UpdateRefsAsync(repoPath, names.Select(name => $"delete {name}\n"));

    private async Task UpdateRefsAsync(string repoPath, IEnumerable<string> lines, CancellationToken ct = default)
    {
        var input = string.Concat(lines);
        if (input.Length > 0 && await git.RunAsync(["--git-dir", repoPath, "update-ref", "--stdin"], ct, input: input) is { ExitCode: not 0 } result)
        {
            throw new InvalidOperationException($"git update-ref failed: {result.Error.Trim()}");
        }
    }

    /// <summary>The record stays; only undoing ends.</summary>
    public async Task ForgetOldAsync(int repoId, string repoPath)
    {
        var limit = time.GetUtcNow().AddDays(-KeptDays);
        var old = await db.PushedRefs.AsNoTracking().Where(r => r.KeptAs != null && r.Push.RepositoryId == repoId && r.Push.PushedAt < limit)
            .Select(r => new { r.Id, Name = r.KeptAs! }).Take(MaxRefs).ToListAsync();
        if (old.Count > 0)
        {
            await DropAsync(repoPath, old.Select(r => r.Name));
            var ids = old.ConvertAll(r => r.Id);
            await db.PushedRefs.Where(r => ids.Contains(r.Id)).ExecuteUpdateAsync(set => set.SetProperty(r => r.KeptAs, (string?)null));
        }
    }
}
