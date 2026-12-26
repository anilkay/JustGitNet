using System.Collections.Concurrent;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Outside;

/// <summary>
/// Keeps a repository on another server and one here the same: one follows the other, or each the other. For every branch and
/// tag a hidden ref remembers where both sides were last equal. It tells which side has changed since, and nothing is
/// overwritten or deleted that has changed on its own: commits of others are never lost.
/// </summary>
public sealed class MirrorService(
    AppDbContext db,
    AccessService access,
    RepoService repos,
    GitRunner git,
    GitReader reader,
    PushLog pushes,
    PullService pulls,
    PushEvents events,
    RemoteGit remotes,
    RemoteFetch fetch,
    SecretBox box,
    JobQueue jobs,
    MirrorTiming timing,
    AuditLog audit,
    TimeProvider time,
    ILogger<MirrorService> logger)
{
    /// <summary>Where both sides were last equal.</summary>
    private const string SentPrefix = $"{PushLog.HiddenPrefix}/mirror/";

    /// <summary>What the other side has, as of the last time it was asked.</summary>
    private const string IncomingPrefix = $"{PushLog.HiddenPrefix}/incoming/";

    private const string Branches = "heads/";

    // The names become arguments of a command, whose length is limited.
    private const int MaxBatch = 100;
    private const int MaxBatchLength = 8 * 1024;
    private const int MaxNamed = 3;

    private sealed record Change(string Name, string? From, string? To);

    public async Task<Mirror?> FindAsync(int repoId, CancellationToken ct = default) =>
        await db.Mirrors.AsNoTracking().SingleOrDefaultAsync(m => m.RepositoryId == repoId, ct);

    /// <param name="token">May be left out if the address stays the same; then the stored one is used.</param>
    public async Task<OpResult> SetAsync(User actor, int repoId, string? address, string? username, string? token, SyncDirection direction)
    {
        if (await RefuseAsync(actor, repoId) is { } refusal)
        {
            return refusal;
        }

        var (remote, error) = RemoteRepo.Parse(address, username, token);
        if (remote is null)
        {
            return OpResult.Invalid(error!);
        }

        // With a new token for the same place, it is still known where both sides were equal. The old token goes to no other place.
        var old = await FindAsync(repoId);
        var isSamePlace = old is not null && old.Url == remote.Address.AbsoluteUri;
        if (remote.Token is null && isSamePlace && box.Open(old!.ProtectedToken) is { Length: > 0 } stored)
        {
            remote = remote with { Token = stored, Username = string.IsNullOrWhiteSpace(username) ? old.Username : remote.Username };
        }

        if (remote.Token is null && direction != SyncDirection.In)
        {
            return OpResult.Invalid("Karşı repoya push yapabilen bir token gerekli.");
        }

        await db.Mirrors.Where(m => m.RepositoryId == repoId).ExecuteDeleteAsync();
        if (!isSamePlace)
        {
            await ForgetSentAsync(repos.PathOf(repoId));
        }

        var mirror = new Mirror
        {
            RepositoryId = repoId,
            Url = remote.Address.AbsoluteUri,
            Username = remote.Username!,
            Direction = direction,
            UserId = actor.Id,
            ProtectedToken = remote.Token is null ? "" : box.Close(remote.Token),
            CreatedAt = time.GetUtcNow(),
            IsPending = true,
        };
        db.Add(mirror);
        await audit.AddAsync(direction switch
        {
            SyncDirection.Out => $"repoyu {remote.Address.Host} sunucusuna eşitlemeye başladı",
            SyncDirection.In => $"repoyu {remote.Address.Host} sunucusundan eşitlemeye başladı",
            _ => $"repoyu {remote.Address.Host} ile iki yönlü eşitlemeye başladı",
        }, actor, repoId);
        await db.SaveChangesAsync();
        db.Entry(mirror).State = EntityState.Detached;
        logger.LogInformation("{Actor} syncs repository {Id} with {Host}: {Direction}", actor.Username, repoId, remote.Address.Host, direction);
        Queue(jobs, repoId);
        return OpResult.Ok;
    }

    public async Task<OpResult> RemoveAsync(User actor, int repoId)
    {
        if (await RefuseAsync(actor, repoId) is { } refusal)
        {
            return refusal;
        }

        if (await db.Mirrors.Where(m => m.RepositoryId == repoId).ExecuteDeleteAsync() > 0)
        {
            await audit.WriteAsync("eşitlemeyi kaldırdı", actor, repoId);
        }

        await ForgetSentAsync(repos.PathOf(repoId));
        logger.LogInformation("{Actor} ended the mirror of repository {Id}", actor.Username, repoId);
        return OpResult.Ok;
    }

    public async Task<OpResult> SyncAsync(User actor, int repoId)
    {
        if (await RefuseAsync(actor, repoId) is { } refusal)
        {
            return refusal;
        }

        await RequestAsync(repoId);
        return OpResult.Ok;
    }

    /// <summary>Call it when something has changed here. Without a mirror it does nothing.</summary>
    public async Task RequestAsync(int repoId, CancellationToken ct = default)
    {
        if (await db.Mirrors.Where(m => m.RepositoryId == repoId).ExecuteUpdateAsync(set => set.SetProperty(m => m.IsPending, true), ct) > 0)
        {
            Queue(jobs, repoId);
        }
    }

    public static void Queue(JobQueue jobs, int repoId) => jobs.Add($"mirror:{repoId}", JobFor(repoId, attempt: 0));

    private static JobQueue.Job JobFor(int repoId, int attempt) => async (services, ct) =>
    {
        await services.GetRequiredService<MirrorService>().RunAsync(repoId, attempt, ct);
        return null;
    };

    private async Task<OpResult?> RefuseAsync(User actor, int repoId) =>
        await access.FindAsync(actor, repoId) is not { } found ? OpResult.NotFound : found.Level != RepoLevel.Full ? OpResult.Forbidden : null;

    public async Task RunAsync(int repoId, int attempt, CancellationToken ct)
    {
        // A later attempt has nothing to do if a push has brought everything over meanwhile.
        if (await FindAsync(repoId, ct) is not { } mirror || (attempt > 0 && !mirror.IsPending))
        {
            return;
        }

        var (error, isWorthRepeating) = await TryAsync(mirror, ct);
        if (!await db.Repositories.AnyAsync(r => r.Id == repoId, ct))
        {
            // Deleted meanwhile, while git still had its files open.
            await GitFolder.DeleteAsync(repos.PathOf(repoId), logger);
            return;
        }

        var now = time.GetUtcNow();
        var failures = isWorthRepeating ? mirror.Failures + 1 : 0;
        await db.Mirrors.Where(m => m.RepositoryId == repoId && m.CreatedAt == mirror.CreatedAt).ExecuteUpdateAsync(
            set => set.SetProperty(m => m.LastSyncAt, now).SetProperty(m => m.LastError, error).SetProperty(m => m.IsPending, error != null).SetProperty(m => m.Failures, failures), ct);
        if (error is null)
        {
            return;
        }

        logger.LogWarning("The mirror of repository {Id} is behind: {Error}", repoId, error);
        if (isWorthRepeating && attempt < timing.Pauses.Count)
        {
            jobs.AddLater($"mirror:{repoId}", timing.Pauses[attempt], JobFor(repoId, attempt + 1));
        }
    }

    private async Task<(string? Error, bool IsWorthRepeating)> TryAsync(Mirror mirror, CancellationToken ct)
    {
        var token = mirror.ProtectedToken.Length == 0 ? null : box.Open(mirror.ProtectedToken);
        if (token is null && mirror.ProtectedToken.Length > 0)
        {
            return ("Token okunamıyor. Bir yedekten dönüldüyse token'ı yeniden girin.", false);
        }

        try
        {
            var remote = new RemoteRepo(new Uri(mirror.Url), mirror.Username, token);
            var path = repos.PathOf(mirror.RepositoryId);
            return mirror.Direction == SyncDirection.Out ? await SendAsync(remote, path, ct) : await ExchangeAsync(mirror, remote, path, ct);
        }
        catch (OutsideException refusal)
        {
            return (refusal.Message, true);
        }
        catch (Exception failure) when (!ct.IsCancellationRequested)
        {
            logger.LogError(failure, "The mirror of repository {Id} failed", mirror.RepositoryId);
            return ("Eşitleme beklenmedik bir hatayla durdu.", true);
        }
    }

    private async Task<(string? Error, bool IsWorthRepeating)> SendAsync(RemoteRepo remote, string path, CancellationToken ct)
    {
        var here = await ListAsync(path, "refs/", ct, "refs/heads/", "refs/tags/");
        var sent = await ListAsync(path, SentPrefix, ct, SentPrefix);
        var deleted = sent.Where(item => !here.ContainsKey(item.Key)).Select(item => new Change(item.Key, item.Value, null)).ToList();
        var changed = here.Where(item => sent.GetValueOrDefault(item.Key) != item.Value).Select(item => new Change(item.Key, sent.GetValueOrDefault(item.Key), item.Value)).ToList();
        if (deleted.Count == 0 && changed.Count == 0)
        {
            // Nothing to send, but whether the token still works and the other side is still the same is only known by asking.
            changed = [.. here.Select(item => new Change(item.Key, item.Value, item.Value))];
        }

        var (error, refused) = await PushAsync(remote, path, deleted, changed, ct);
        return error is not null ? (error, true) : (Summarize(refused), false);
    }

    private static string? Summarize(List<string> problems) => problems.Count == 0 ? null
        : string.Join("; ", problems.Take(MaxNamed)) + (problems.Count > MaxNamed ? $"; ve {problems.Count - MaxNamed} tane daha" : "");

    /// <summary>An error if nothing can be sent at all, or else the refs that were refused, each with the reason.</summary>
    private async Task<(string? Error, List<string> Refused)> PushAsync(RemoteRepo remote, string path, List<Change> deleted, List<Change> changed, CancellationToken ct)
    {
        // Deletions go first and on their own: "a" has to be gone before there can be an "a/b".
        var refused = new List<string>();
        foreach (var batch in Split(deleted).Concat(Split(changed)))
        {
            var leases = batch.Where(c => c.From is not null).Select(c => $"--force-with-lease=refs/{c.Name}:{c.From}");
            var result = await remotes.RunAsync(
                remote, ["--git-dir", path, "push", "--porcelain", "--no-verify", .. leases, null, .. batch.Select(c => $"{c.To}:refs/{c.Name}")], ct);
            var answers = Read(result.Output);
            if (result.ExitCode != 0 && !answers.Values.Any(reason => reason is not null))
            {
                logger.LogWarning("git push: {Error}", result.Error.Trim());
                return (RemoteGit.Explain(result.Error), refused);
            }

            var done = batch.Where(c => answers.TryGetValue("refs/" + c.Name, out var reason) && reason is null).ToList();
            await RememberAsync(path, done, ct);
            refused.AddRange(batch.Except(done).Select(c => $"{ShortNameOf(c.Name)}: {Explain(answers.GetValueOrDefault("refs/" + c.Name) ?? "")}"));
        }

        return (null, refused);
    }

    // ---- What comes from there ----

    private async Task<(string? Error, bool IsWorthRepeating)> ExchangeAsync(Mirror mirror, RemoteRepo remote, string path, CancellationToken ct)
    {
        var repoId = mirror.RepositoryId;
        var repo = await db.Repositories.AsNoTracking().Include(r => r.Owner).SingleAsync(r => r.Id == repoId, ct);
        if (repo.IsArchived)
        {
            return ("Bu repo arşivde, bu yüzden eşitlenmiyor.", false);
        }

        if (await db.RepoImports.AnyAsync(i => i.RepositoryId == repoId && i.Error == null, ct))
        {
            return ("İçe aktarma sürüyor, eşitleme ondan sonra başlar.", true);
        }

        // Whatever is new there comes to hidden refs first. Not all at once ("--atomic"): "a" may have made room for an "a/b".
        if (await fetch.RunAsync(repoId, path, remote, [], ["--prune"], [$"+refs/{Branches}*:{IncomingPrefix}{Branches}*", $"+refs/tags/*:{IncomingPrefix}tags/*"], ct) is { } problem)
        {
            return (problem, true);
        }

        var there = await ListAsync(path, IncomingPrefix, ct, IncomingPrefix);
        var here = await ListAsync(path, "refs/", ct, "refs/heads/", "refs/tags/");
        var known = await ListAsync(path, SentPrefix, ct, SentPrefix);
        if (there.Count == 0 && known.Count > 0)
        {
            return ("Karşıdaki repo artık boş. Yanlışlıkla olmuş olabilir, bu yüzden burada hiçbir şey silinmedi. Doğruysa eşitlemeyi kaldırıp yeniden kurun.", false);
        }

        List<Change> taken = [], sent = [], equal = [];
        List<string> problems = [];
        foreach (var name in here.Keys.Union(there.Keys).Union(known.Keys))
        {
            var (ours, theirs) = (here.GetValueOrDefault(name), there.GetValueOrDefault(name));
            var step = await SyncRule.DecideAsync(
                known.GetValueOrDefault(name), ours, theirs, name.StartsWith(Branches, StringComparison.Ordinal), (from, to) => LeadsToAsync(path, from, to, ct));
            switch (step)
            {
                case SyncStep.Take:
                    taken.Add(new Change(name, ours, theirs));
                    break;
                case SyncStep.Send when mirror.Direction == SyncDirection.Both:
                    sent.Add(new Change(name, theirs, ours));
                    break;
                case SyncStep.Clash:
                    problems.Add($"{ShortNameOf(name)}: iki tarafta da değişmiş, üzerine yazılmadı");
                    break;
                case SyncStep.None when known.GetValueOrDefault(name) != ours:
                    equal.Add(new Change(name, null, ours));
                    break;
            }
        }

        await RememberAsync(path, equal, ct);
        if (taken.Count > 0)
        {
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == mirror.UserId, ct) ?? repo.Owner;
            problems.AddRange(await TakeAsync(user, repoId, path, remote, taken, isFirst: !here.Keys.Any(name => name.StartsWith(Branches, StringComparison.Ordinal)), ct));
        }

        if (sent.Count == 0 && mirror is { Direction: SyncDirection.Both, LastSyncAt: null } && here.FirstOrDefault(item => there.GetValueOrDefault(item.Key) == item.Value) is { Key: { } any, Value: var id })
        {
            // Whether the token may push there should not turn out weeks later.
            sent.Add(new Change(any, id, id));
        }

        var (error, refused) = await PushAsync(remote, path, [.. sent.Where(c => c.To is null)], [.. sent.Where(c => c.To is not null)], ct);
        return error is not null ? (error, true) : (Summarize([.. problems, .. refused]), false);
    }

    /// <summary>Whether the second commit has the first in its history. Not if one of them is no commit.</summary>
    private async Task<bool> LeadsToAsync(string path, string from, string to, CancellationToken ct) =>
        (await git.RunAsync(["--git-dir", path, "merge-base", "--is-ancestor", from, to], ct)).ExitCode == 0;

    /// <summary>
    /// Changes branches and tags here as a push would: it is in the list of pushes, can be undone there, and ends pull requests.
    /// The branch rules do not apply. They hold for those who push here; who may change what there is for the other server to say.
    /// </summary>
    private async Task<List<string>> TakeAsync(User user, int repoId, string path, RemoteRepo remote, List<Change> changes, bool isFirst, CancellationToken ct)
    {
        var problems = new List<string>();
        var head = await reader.ReadHeadAsync(path, ct);
        var lastHead = changes.Find(c => c.To is null && "refs/" + c.Name == head);
        string? theirHead = null;
        if (isFirst || lastHead is not null)
        {
            theirHead = RemoteFetch.ReadHead((await remotes.RunAsync(remote, ["ls-remote", "--symref", null, "HEAD"], ct)).Output);
        }

        var commands = changes.Where(c => c != lastHead).ToDictionary(c => new RefCommand(c.From ?? Zeros(c.To!), c.To ?? Zeros(c.From!), "refs/" + c.Name));
        var landed = await ApplyAsync(user, repoId, path, remote, commands, problems, ct);

        // The default branch goes only if there is another one to take its place.
        if (theirHead is not null && theirHead != head && (await reader.ListBranchesAsync(path, ct)).Any(branch => "refs/heads/" + branch.Name == theirHead))
        {
            await git.RunAsync(["--git-dir", path, "symbolic-ref", "HEAD", theirHead], ct);
            if (lastHead is not null)
            {
                landed.AddRange(await ApplyAsync(user, repoId, path, remote, new() { [new RefCommand(lastHead.From!, Zeros(lastHead.From!), head)] = lastHead }, problems, ct));
            }
        }
        else if (lastHead is not null)
        {
            problems.Add($"{ShortNameOf(lastHead.Name)}: karşıda silinmiş, ama burada varsayılan branch olduğu için duruyor");
        }

        if (landed.Count > 0)
        {
            await reader.FixHeadAsync(path, CancellationToken.None);
            var now = time.GetUtcNow();
            await db.Repositories.Where(r => r.Id == repoId).ExecuteUpdateAsync(set => set.SetProperty(r => r.LastPushAt, now), CancellationToken.None);
            events.Announce(user, repoId, landed, isFromSync: true);
            await pulls.SettleAsync(user, repoId, path, landed);
            logger.LogInformation("Repository {Id} got {Count} changed refs from {Host}", repoId, landed.Count, remote.Address.Host);
        }

        return problems;
    }

    private static string Zeros(string id) => new('0', id.Length);

    private async Task<List<RefCommand>> ApplyAsync(
        User user, int repoId, string path, RemoteRepo remote, Dictionary<RefCommand, Change> commands, List<string> problems, CancellationToken ct)
    {
        if (commands.Count == 0)
        {
            return [];
        }

        var pending = await pushes.PrepareAsync(path, [.. commands.Keys], isUnchecked: false, ct);
        var landed = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            // Deletions first, as when sending. All in one go is quick; one by one is for when something is in the way.
            foreach (var group in commands.Keys.GroupBy(c => c.IsDelete).OrderByDescending(g => g.Key))
            {
                if (await MoveAsync(path, group))
                {
                    landed.UnionWith(group.Select(c => c.RefName));
                    continue;
                }

                foreach (var command in group)
                {
                    if (await MoveAsync(path, [command]))
                    {
                        landed.Add(command.RefName);
                    }
                    else if (await FindRefAsync(path, command.RefName) == (command.IsCreate ? null : command.OldId))
                    {
                        // Otherwise somebody has just pushed here. That push asks for a new round itself.
                        problems.Add($"{ShortNameOf(commands[command].Name)}: burada bu adla kaydedilemedi");
                    }
                }
            }
        }
        finally
        {
            await pushes.SettleAsync(user, repoId, path, pending, landed, syncedFrom: remote.Address.Host);
        }

        await RememberAsync(path, [.. commands.Where(item => landed.Contains(item.Key.RefName)).Select(item => item.Value)], CancellationToken.None);
        return [.. commands.Keys.Where(c => landed.Contains(c.RefName))];
    }

    /// <summary>All of them or none, and only if each is still where it was.</summary>
    private async Task<bool> MoveAsync(string path, IEnumerable<RefCommand> commands) =>
        (await git.RunAsync(["--git-dir", path, "update-ref", "--no-deref", "--stdin"], input: string.Concat(commands.Select(c =>
            c.IsDelete ? $"delete {c.RefName} {c.OldId}\n" : c.IsCreate ? $"create {c.RefName} {c.NewId}\n" : $"update {c.RefName} {c.NewId} {c.OldId}\n")))).ExitCode == 0;

    private async Task<string?> FindRefAsync(string path, string name) =>
        await git.RunAsync(["--git-dir", path, "show-ref", "--verify", "--hash", name]) is { ExitCode: 0 } found ? found.Output.Trim() : null;

    // ---- Refs ----

    private static string ShortNameOf(string name) => name[(name.IndexOf('/') + 1)..];

    /// <summary>For each ref null if it is there now, or git's reason why not.</summary>
    private static Dictionary<string, string?> Read(string output)
    {
        // "!\trefs/heads/x:refs/heads/x\t[rejected] (stale info)"
        var answers = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n'))
        {
            if (line.Split('\t') is [{ Length: 1 } sign, var names, var summary])
            {
                answers[names[(names.LastIndexOf(':') + 1)..]] = sign == "!" ? summary : null;
            }
        }

        return answers;
    }

    private static string Explain(string reason) =>
        reason.Contains("stale info", StringComparison.Ordinal) ? "hedefte başkası değiştirmiş, üzerine yazılmadı"
        : reason.Contains("fetch first", StringComparison.Ordinal) || reason.Contains("non-fast-forward", StringComparison.Ordinal) ? "hedefte burada olmayan commit'ler var, üzerine yazılmadı"
        : reason.Contains("already exists", StringComparison.Ordinal) ? "hedefte aynı adla başka bir tag var, üzerine yazılmadı"
        : reason.Contains("workflow", StringComparison.OrdinalIgnoreCase) ? "hedef kabul etmedi, token'ın workflow dosyalarını değiştirme izni yok"
        : reason.Contains("protected branch", StringComparison.OrdinalIgnoreCase) ? "hedefte korunan bir branch, token'ın ona push izni yok"
        : $"hedef kabul etmedi {reason[(reason.IndexOf(']') + 1)..].Trim()}".TrimEnd();

    private static IEnumerable<List<Change>> Split(IEnumerable<Change> changes)
    {
        var batch = new List<Change>();
        var length = 0;
        foreach (var change in changes)
        {
            if (batch.Count == MaxBatch || (length > 0 && length + change.Name.Length > MaxBatchLength))
            {
                yield return batch;
                (batch, length) = ([], 0);
            }

            batch.Add(change);
            length += change.Name.Length;
        }

        if (batch.Count > 0)
        {
            yield return batch;
        }
    }

    /// <summary>"heads/main" and its id. The prefix is what is left out of the names.</summary>
    private async Task<Dictionary<string, string>> ListAsync(string path, string prefix, CancellationToken ct, params string[] patterns)
    {
        var result = await git.RunAsync(["--git-dir", path, "for-each-ref", "--format=%(objectname) %(refname)", .. patterns], ct);
        return result.ExitCode != 0
            ? throw new InvalidOperationException($"git for-each-ref failed: {result.Error.Trim()}")
            : result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(' ', 2)).ToDictionary(f => f[1][prefix.Length..], f => f[0], StringComparer.Ordinal);
    }

    private Task RememberAsync(string path, List<Change> done, CancellationToken ct) =>
        UpdateRefsAsync(path, done.Select(c => c.To is null ? $"delete {SentPrefix}{c.Name}\n" : $"update {SentPrefix}{c.Name} {c.To}\n"), ct);

    private async Task ForgetSentAsync(string path) =>
        await UpdateRefsAsync(path, (await ListAsync(path, "", CancellationToken.None, SentPrefix, IncomingPrefix)).Keys.Select(name => $"delete {name}\n"), CancellationToken.None);

    private async Task UpdateRefsAsync(string path, IEnumerable<string> lines, CancellationToken ct)
    {
        var input = string.Concat(lines);
        if (input.Length > 0 && await git.RunAsync(["--git-dir", path, "update-ref", "--stdin"], ct, input: input) is { ExitCode: not 0 } result)
        {
            throw new InvalidOperationException($"git update-ref failed: {result.Error.Trim()}");
        }
    }
}

public enum SyncStep
{
    /// <summary>Both sides are the same.</summary>
    None,
    Take,
    Send,
    Clash,
}

public static class SyncRule
{
    /// <summary>What to do about a branch or tag. Null stands for one that is not there.</summary>
    /// <param name="known">What both sides had when they were last equal.</param>
    /// <param name="leadsTo">Whether the second commit has the first in its history.</param>
    public static async Task<SyncStep> DecideAsync(string? known, string? here, string? there, bool isBranch, Func<string, string, Task<bool>> leadsTo) =>
        here == there ? SyncStep.None
        : here == known ? SyncStep.Take
        : there == known ? SyncStep.Send

        // Both have changed. Something new counts for more than a deletion.
        : here is null ? SyncStep.Take
        : there is null ? SyncStep.Send
        : !isBranch ? SyncStep.Clash
        : await leadsTo(here, there) ? SyncStep.Take
        : await leadsTo(there, here) ? SyncStep.Send
        : SyncStep.Clash;
}

/// <summary>How long to wait before each new attempt. A push in between makes one at once.</summary>
public sealed class MirrorTiming
{
    /// <summary>How often to look for something new on the other servers.</summary>
    public TimeSpan LookEvery { get; set; } = TimeSpan.FromMinutes(5);

    public IReadOnlyList<TimeSpan> Pauses { get; set; } = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10), TimeSpan.FromHours(1)];
}

/// <summary>Other servers do not say when something has changed there, so they are asked.</summary>
public sealed class MirrorTimer(IServiceScopeFactory scopes, JobQueue jobs, MirrorTiming timing, TimeProvider time, ILogger<MirrorTimer> logger) : BackgroundService
{
    private static readonly TimeSpan Longest = TimeSpan.FromHours(6);

    private readonly ConcurrentDictionary<int, bool> _queued = new();

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var ticks = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await ticks.WaitForNextTickAsync(ct))
        {
            try
            {
                await LookAsync(ct);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogError(error, "It could not be seen which repositories have to be synced");
            }
        }
    }

    /// <summary>Queues those whose time has come, and returns them. After failures the time doubles, up to six hours.</summary>
    public async Task<IReadOnlyList<int>> LookAsync(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = time.GetUtcNow();
        var all = await db.Mirrors.AsNoTracking().Where(m => m.Direction != SyncDirection.Out && db.Repositories.Any(r => r.Id == m.RepositoryId && !r.IsArchived))
            .Select(m => new { m.RepositoryId, m.LastSyncAt, m.Failures }).ToListAsync(ct);
        List<int> due = [.. all.Where(m => m.LastSyncAt is null || now - m.LastSyncAt >= PauseAfter(m.Failures)).Select(m => m.RepositoryId).Where(id => _queued.TryAdd(id, true))];
        foreach (var id in due)
        {
            var isAdded = jobs.Add($"mirror:{id}", async (services, stop) =>
            {
                try
                {
                    await services.GetRequiredService<MirrorService>().RunAsync(id, attempt: 0, stop);
                }
                finally
                {
                    _queued.TryRemove(id, out _);
                }

                return null;
            });
            if (!isAdded)
            {
                _queued.TryRemove(id, out _);
            }
        }

        return due;
    }

    private TimeSpan PauseAfter(int failures)
    {
        var pause = timing.LookEvery * Math.Pow(2, Math.Min(failures, 10));
        return pause < Longest ? pause : timing.LookEvery > Longest ? timing.LookEvery : Longest;
    }
}
