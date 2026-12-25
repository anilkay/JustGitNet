using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Outside;

/// <summary>
/// Keeps a repository on another server the same as one here. What was last sent is remembered in hidden refs. A branch there
/// is only ever overwritten or deleted if it still is what this server has put there: commits of others are never lost.
/// </summary>
public sealed class MirrorService(
    AppDbContext db,
    AccessService access,
    RepoService repos,
    GitRunner git,
    RemoteGit remotes,
    SecretBox box,
    JobQueue jobs,
    MirrorTiming timing,
    AuditLog audit,
    TimeProvider time,
    ILogger<MirrorService> logger)
{
    private const string SentPrefix = $"{PushLog.HiddenPrefix}/mirror/";

    // The names become arguments of a command, whose length is limited.
    private const int MaxBatch = 100;
    private const int MaxBatchLength = 8 * 1024;
    private const int MaxNamed = 3;

    private sealed record Change(string Name, string? From, string? To);

    public async Task<Mirror?> FindAsync(int repoId, CancellationToken ct = default) =>
        await db.Mirrors.AsNoTracking().SingleOrDefaultAsync(m => m.RepositoryId == repoId, ct);

    public async Task<OpResult> SetAsync(User actor, int repoId, string? address, string? username, string? token)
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

        if (remote.Token is null)
        {
            return OpResult.Invalid("Hedefe push yapabilen bir token gerekli.");
        }

        // With a new token for the same place, what was sent there is still known to be from here.
        var isSamePlace = await FindAsync(repoId) is { } old && old.Url == remote.Address.AbsoluteUri;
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
            ProtectedToken = box.Close(remote.Token),
            CreatedAt = time.GetUtcNow(),
            IsPending = true,
        };
        db.Add(mirror);
        await audit.AddAsync($"repoyu {remote.Address.Host} sunucusuna aynalamaya başladı", actor, repoId);
        await db.SaveChangesAsync();
        db.Entry(mirror).State = EntityState.Detached;
        logger.LogInformation("{Actor} mirrors repository {Id} to {Host}", actor.Username, repoId, remote.Address.Host);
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
            await audit.WriteAsync("aynayı kaldırdı", actor, repoId);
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

    private async Task RunAsync(int repoId, int attempt, CancellationToken ct)
    {
        // A later attempt has nothing to do if a push has brought everything over meanwhile.
        if (await FindAsync(repoId, ct) is not { } mirror || (attempt > 0 && !mirror.IsPending))
        {
            return;
        }

        var (error, isWorthRepeating) = await TryAsync(mirror, ct);
        var now = time.GetUtcNow();
        await db.Mirrors.Where(m => m.RepositoryId == repoId && m.CreatedAt == mirror.CreatedAt).ExecuteUpdateAsync(
            set => set.SetProperty(m => m.LastSyncAt, now).SetProperty(m => m.LastError, error).SetProperty(m => m.IsPending, error != null), ct);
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
        if (box.Open(mirror.ProtectedToken) is not { } token)
        {
            return ("Token okunamıyor. Bir yedekten dönüldüyse aynayı yeniden kurun.", false);
        }

        try
        {
            return await SendAsync(new RemoteRepo(new Uri(mirror.Url), mirror.Username, token), repos.PathOf(mirror.RepositoryId), ct);
        }
        catch (OutsideException refusal)
        {
            return (refusal.Message, true);
        }
        catch (Exception failure) when (!ct.IsCancellationRequested)
        {
            logger.LogError(failure, "The mirror of repository {Id} failed", mirror.RepositoryId);
            return ("Aynalama beklenmedik bir hatayla durdu.", true);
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
                return (RemoteGit.Explain(result.Error), true);
            }

            var done = batch.Where(c => answers.TryGetValue("refs/" + c.Name, out var reason) && reason is null).ToList();
            await RememberAsync(path, done, ct);
            refused.AddRange(batch.Except(done).Select(c => $"{ShortNameOf(c.Name)}: {Explain(answers.GetValueOrDefault("refs/" + c.Name) ?? "")}"));
        }

        return refused.Count == 0 ? (null, false)
            : (string.Join("; ", refused.Take(MaxNamed)) + (refused.Count > MaxNamed ? $"; ve {refused.Count - MaxNamed} tane daha" : ""), false);
    }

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
        await UpdateRefsAsync(path, (await ListAsync(path, SentPrefix, CancellationToken.None, SentPrefix)).Keys.Select(name => $"delete {SentPrefix}{name}\n"), CancellationToken.None);

    private async Task UpdateRefsAsync(string path, IEnumerable<string> lines, CancellationToken ct)
    {
        var input = string.Concat(lines);
        if (input.Length > 0 && await git.RunAsync(["--git-dir", path, "update-ref", "--stdin"], ct, input: input) is { ExitCode: not 0 } result)
        {
            throw new InvalidOperationException($"git update-ref failed: {result.Error.Trim()}");
        }
    }
}

/// <summary>How long to wait before each new attempt. A push in between makes one at once.</summary>
public sealed class MirrorTiming
{
    public IReadOnlyList<TimeSpan> Pauses { get; set; } = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10), TimeSpan.FromHours(1)];
}
