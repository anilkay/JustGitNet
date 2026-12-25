using System.Collections.Concurrent;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Outside;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace JustGitNet.Repos;

public sealed record DiskSpace(long Free, long Total)
{
    // About as much as the largest push may need.
    private const long Little = 2L * 1024 * 1024 * 1024;

    public bool IsLow => Free < Little || Free < Total / 20;
}

public sealed record StoredRepo(int Id, string FullName, long Size, DateTimeOffset? MaintainedAt, bool IsWaiting);

/// <summary>Leftovers are folders that belong to no repository.</summary>
public sealed record StorageReport(DiskSpace? Disk, long DatabaseSize, IReadOnlyList<StoredRepo> Repos, IReadOnlyList<(string Name, long Size)> Leftovers);

/// <summary>Tells where the space went, and has git tidy up the repositories.</summary>
public sealed class StorageService(IServiceScopeFactory scopes, JobQueue jobs, GitRunner git, IOptions<AppOptions> options, TimeProvider time, ILogger<StorageService> logger)
{
    /// <summary>A repository that has changed is tidied up this often.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromDays(7);

    // One after the other: it needs much of the disk and the processor.
    private const string JobKey = "maintenance";

    private readonly ConcurrentDictionary<int, bool> _waiting = [];
    private readonly AppOptions _options = options.Value;

    /// <summary>The disk with the data; null if the system does not say.</summary>
    public DiskSpace? ReadDisk()
    {
        try
        {
            var disk = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(_options.DataPath)! : _options.DataPath);
            return new DiskSpace(disk.AvailableFreeSpace, disk.TotalSize);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The largest first.</summary>
    public async Task<StorageReport> ReadAsync(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var repos = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Repositories.AsNoTracking().Include(r => r.Owner).ToListAsync(ct);
        var sizes = new ConcurrentDictionary<string, long>();
        Parallel.ForEach(
            new DirectoryInfo(_options.ReposPath).EnumerateDirectories(), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            folder => sizes[folder.Name] = FolderSize.Of(folder.FullName));

        var stored = repos.Select(r => new StoredRepo(
            r.Id, $"{r.Owner.Username}/{r.Name}", sizes.GetValueOrDefault($"{r.Id}.git"), r.MaintainedAt, _waiting.ContainsKey(r.Id)));
        var known = repos.Select(r => $"{r.Id}.git").ToHashSet();
        return new StorageReport(
            ReadDisk(),
            new[] { "", "-wal", "-shm" }.Select(end => new FileInfo(_options.DatabasePath + end)).Where(file => file.Exists).Sum(file => file.Length),
            [.. stored.OrderByDescending(r => r.Size).ThenBy(r => r.FullName, StringComparer.Ordinal)],
            [.. sizes.Where(item => !known.Contains(item.Key)).Select(item => (item.Key, item.Value)).OrderByDescending(item => item.Value)]);
    }

    /// <summary>Tidies up a repository when its turn comes. Asked twice, it does it once.</summary>
    public void Maintain(int repoId)
    {
        if (!_waiting.TryAdd(repoId, true))
        {
            return;
        }

        var isAdded = jobs.Add(JobKey, async (services, ct) =>
        {
            try
            {
                await MaintainAsync(services, repoId, ct);
            }
            finally
            {
                _waiting.TryRemove(repoId, out _);
            }

            return null;
        });
        if (!isAdded)
        {
            _waiting.TryRemove(repoId, out _);
        }
    }

    /// <summary>Those that have changed since the last time, which was long enough ago.</summary>
    public async Task MaintainDueAsync(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var limit = time.GetUtcNow() - Interval;
        var due = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Repositories
            .Where(r => r.LastPushAt != null && (r.MaintainedAt == null ? r.CreatedAt < limit : r.MaintainedAt < limit && r.LastPushAt > r.MaintainedAt))
            .OrderBy(r => r.MaintainedAt).Select(r => r.Id).Take(100).ToListAsync(ct);
        due.ForEach(Maintain);
    }

    private async Task MaintainAsync(IServiceProvider services, int repoId, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        if (!await db.Repositories.AnyAsync(r => r.Id == repoId, ct) || await services.GetRequiredService<ImportService>().IsRunningAsync(repoId, ct))
        {
            return;
        }

        var path = services.GetRequiredService<RepoService>().PathOf(repoId);
        var before = FolderSize.Of(path);
        var started = time.GetUtcNow();
        await services.GetRequiredService<PushLog>().ForgetOldAsync(repoId, path);

        // What no ref leads to stays for two weeks, so that a push that is just arriving loses nothing.
        var result = await git.RunAsync(["--git-dir", path, "-c", "gc.autoDetach=false", "-c", "pack.threads=1", "gc", "--quiet"], ct);
        if (result.ExitCode != 0)
        {
            logger.LogWarning("git gc in repository {Id}: {Error}", repoId, result.Error.Trim());
        }

        // Noted in any case: a repository that git cannot tidy up is not tried every hour.
        await db.Repositories.Where(r => r.Id == repoId).ExecuteUpdateAsync(set => set.SetProperty(r => r.MaintainedAt, started), ct);
        logger.LogInformation("Repository {Id} was tidied up: {Before} bytes before, {After} after", repoId, before, FolderSize.Of(path));
    }
}

/// <summary>Looks every hour whether a repository is due.</summary>
public sealed class StorageTimer(StorageService storage, ILogger<StorageTimer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var hours = new PeriodicTimer(TimeSpan.FromHours(1));
        while (await hours.WaitForNextTickAsync(ct))
        {
            try
            {
                await storage.MaintainDueAsync(ct);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogError(error, "Repositories could not be checked for maintenance");
            }
        }
    }
}
