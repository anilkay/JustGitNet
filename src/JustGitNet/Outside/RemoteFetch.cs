using JustGitNet.Data;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace JustGitNet.Outside;

/// <summary>Brings commits from another server, but no more than a push may bring, and none for a repository that is gone.</summary>
public sealed class RemoteFetch(RemoteGit remotes, AppDbContext db, IOptions<AppOptions> options, ILogger<RemoteFetch> logger)
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(1);

    /// <summary>Returns what went wrong, for the user, or null.</summary>
    public async Task<string?> RunAsync(
        int repoId, string path, RemoteRepo remote, IReadOnlyList<string> settings, IReadOnlyList<string> how, IReadOnlyList<string> refs, CancellationToken ct)
    {
        // All of it: a great many branches take room as well.
        var before = FolderSize.Of(path);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var fetching = remotes.RunAsync(
            remote,
            ["--git-dir", path, .. settings, "-c", "gc.auto=0", "-c", "maintenance.auto=false", "fetch", "--quiet", "--no-tags", "--no-write-fetch-head", .. how, null, .. refs],
            stop.Token);

        // git has no limit for what it fetches, so the folder is watched.
        string? reason = null;
        while (await Task.WhenAny(fetching, Task.Delay(LookEvery, ct)) != fetching)
        {
            ct.ThrowIfCancellationRequested();
            reason = FolderSize.Of(path) - before > options.Value.MaxPushBytes ? "Repo, bu sunucunun izin verdiğinden büyük (MaxPushBytes ayarı)."
                : !await db.Repositories.AnyAsync(r => r.Id == repoId, ct) ? "Repo silindi."
                : null;
            if (reason is not null)
            {
                await stop.CancelAsync();
                break;
            }
        }

        await ((Task)fetching).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (reason is not null)
        {
            return reason;
        }

        var fetched = await fetching;
        if (fetched.ExitCode == 0)
        {
            return null;
        }

        logger.LogWarning("git fetch: {Error}", fetched.Error.Trim());
        return RemoteGit.Explain(fetched.Error);
    }

    /// <summary>The full name of the default branch in what "ls-remote --symref" has printed: "ref: refs/heads/main\tHEAD".</summary>
    public static string? ReadHead(string output)
    {
        const string start = "ref: ";
        return output.Split('\n').FirstOrDefault(line => line.StartsWith(start, StringComparison.Ordinal))?[start.Length..].Split('\t')[0];
    }
}
