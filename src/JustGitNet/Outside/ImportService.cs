using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Outside;

/// <summary>Fills an empty repository with the branches and tags of one on another server, while its user does something else.</summary>
public sealed class ImportService(
    AppDbContext db,
    AccessService access,
    RepoService repos,
    GitRunner git,
    GitReader reader,
    RemoteGit remotes,
    RemoteFetch fetch,
    JobQueue jobs,
    MirrorService mirrors,
    AuditLog audit,
    TimeProvider time,
    ILogger<ImportService> logger)
{
    /// <summary>That many of one user run at the same time, so that some room is left for others.</summary>
    public const int MaxPerUser = 2;

    /// <summary>Null if nothing is going on and nothing went wrong.</summary>
    public async Task<RepoImport?> FindAsync(int repoId, CancellationToken ct = default) =>
        await db.RepoImports.AsNoTracking().SingleOrDefaultAsync(i => i.RepositoryId == repoId, ct);

    public Task<bool> IsRunningAsync(int repoId, CancellationToken ct = default) =>
        db.RepoImports.AnyAsync(i => i.RepositoryId == repoId && i.Error == null, ct);

    /// <summary>Makes a new repository and begins to fill it. If the address is no good, nothing is made.</summary>
    public async Task<(OpResult Result, Repository? Repo)> CreateAsync(User owner, string name, string? address, string? username, string? token)
    {
        var (remote, error) = RemoteRepo.Parse(address, username, token);
        if (remote is null)
        {
            return (OpResult.Invalid(error!), null);
        }

        if (await IsTooMuchAsync(owner.Id))
        {
            return (TooMuch, null);
        }

        var (result, repo) = await repos.CreateAsync(owner, name);
        if (repo is not null && await BeginAsync(owner, repo.Id, owner.Id, remote) is { Status: not OpStatus.Ok } refusal)
        {
            // Another one has begun at the same moment. The repository is there now, and its page offers to try again.
            await db.RepoImports.Where(i => i.RepositoryId == repo.Id).ExecuteDeleteAsync();
            db.Add(new RepoImport { RepositoryId = repo.Id, Url = remote.Address.AbsoluteUri, StartedAt = time.GetUtcNow(), Error = refusal.Message });
            await db.SaveChangesAsync();
        }

        return (result, repo);
    }

    /// <summary>For a repository that is empty, such as after an attempt that failed.</summary>
    public async Task<OpResult> StartAsync(User actor, int repoId, string? address, string? username, string? token)
    {
        if (await access.FindAsync(actor, repoId) is not { } found)
        {
            return OpResult.NotFound;
        }

        if (found.Level != RepoLevel.Full)
        {
            return OpResult.Forbidden;
        }

        if (found.Repo.IsArchived)
        {
            return OpResult.Invalid("Bu repo arşivlendi.");
        }

        var (remote, error) = RemoteRepo.Parse(address, username, token);
        if (remote is null)
        {
            return OpResult.Invalid(error!);
        }

        return await BeginAsync(actor, repoId, found.Repo.OwnerId, remote);
    }

    private static OpResult TooMuch => OpResult.Invalid($"Aynı anda en fazla {MaxPerUser} repo içe aktarılabilir. Biri bitince yeniden deneyin.");

    private async Task<bool> IsTooMuchAsync(int ownerId) =>
        await db.RepoImports.CountAsync(i => i.Error == null && db.Repositories.Any(r => r.Id == i.RepositoryId && r.OwnerId == ownerId)) >= MaxPerUser;

    private async Task<bool> IsEmptyAsync(string path) =>
        await git.RunAsync(["--git-dir", path, "for-each-ref", "--count=1"]) is { ExitCode: 0, Output: "" };

    private async Task<OpResult> BeginAsync(User actor, int repoId, int ownerId, RemoteRepo remote)
    {
        // The write lock taken here keeps what is checked true until it is saved, so two clicks do not begin twice.
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            if (await IsRunningAsync(repoId))
            {
                return OpResult.Invalid("Bu repo şu anda içe aktarılıyor.");
            }

            if (!await IsEmptyAsync(repos.PathOf(repoId)))
            {
                return OpResult.Invalid("Yalnızca boş bir repoya içe aktarılabilir.");
            }

            if (await IsTooMuchAsync(ownerId))
            {
                return TooMuch;
            }

            await db.RepoImports.Where(i => i.RepositoryId == repoId).ExecuteDeleteAsync();
            var import = new RepoImport { RepositoryId = repoId, Url = remote.Address.AbsoluteUri, StartedAt = time.GetUtcNow() };
            db.Add(import);
            await audit.AddAsync($"{remote.Address.Host} adresinden içe aktarmayı başlattı", actor, repoId);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            db.Entry(import).State = EntityState.Detached;
        }

        logger.LogInformation("{Actor} imports {Host} into repository {Id}", actor.Username, remote.Address.Host, repoId);

        // The token stays in memory. If the server stops meanwhile, the user is asked to begin again.
        var isAdded = jobs.Add($"import:{repoId}", async (services, ct) =>
        {
            await services.GetRequiredService<ImportService>().RunAsync(repoId, remote, ct);
            return null;
        });
        if (!isAdded)
        {
            await db.RepoImports.Where(i => i.RepositoryId == repoId).ExecuteUpdateAsync(set => set.SetProperty(i => i.Error, "Sunucu şu anda iş almıyor. Yeniden deneyin."));
        }

        return OpResult.Ok;
    }

    private async Task RunAsync(int repoId, RemoteRepo remote, CancellationToken ct)
    {
        var path = repos.PathOf(repoId);
        string? error;
        try
        {
            error = await FetchAsync(repoId, path, remote, ct);
        }
        catch (OutsideException refusal)
        {
            error = refusal.Message;
        }
        catch (Exception failure) when (!ct.IsCancellationRequested)
        {
            logger.LogError(failure, "The import into repository {Id} failed", repoId);
            error = "İçe aktarma beklenmedik bir hatayla durdu.";
        }

        if (!await db.Repositories.AnyAsync(r => r.Id == repoId, ct))
        {
            // Deleted meanwhile, while git still had its files open.
            await GitFolder.DeleteAsync(path, logger);
        }
        else if (error is null)
        {
            var now = time.GetUtcNow();
            await db.Repositories.Where(r => r.Id == repoId).ExecuteUpdateAsync(set => set.SetProperty(r => r.LastPushAt, now), ct);
            await db.RepoImports.Where(i => i.RepositoryId == repoId).ExecuteDeleteAsync(ct);
            logger.LogInformation("The import into repository {Id} is complete", repoId);
            await mirrors.RequestAsync(repoId, ct);
        }
        else
        {
            RemoveRemains(path);
            await db.RepoImports.Where(i => i.RepositoryId == repoId).ExecuteUpdateAsync(set => set.SetProperty(i => i.Error, error), ct);
            logger.LogWarning("The import into repository {Id} failed: {Error}", repoId, error);
        }
    }

    /// <summary>Returns what went wrong, or null.</summary>
    private async Task<string?> FetchAsync(int repoId, string path, RemoteRepo remote, CancellationToken ct)
    {
        // Quick, and it says whether the address and the token are right.
        var asked = await remotes.RunAsync(remote, ["ls-remote", "--symref", null, "HEAD"], ct);
        if (asked.ExitCode != 0)
        {
            logger.LogWarning("git ls-remote: {Error}", asked.Error.Trim());
            return RemoteGit.Explain(asked.Error);
        }

        if (await fetch.RunAsync(repoId, path, remote, ["-c", "fetch.unpackLimit=1"], ["--atomic"], ["+refs/heads/*:refs/heads/*", "+refs/tags/*:refs/tags/*"], ct) is { } problem)
        {
            return problem;
        }

        if (await IsEmptyAsync(path))
        {
            return "Karşıdaki repo boş.";
        }

        // Taken only if it is one of the branches that came.
        var head = RemoteFetch.ReadHead(asked.Output);
        if (head is not null && (await reader.ListBranchesAsync(path, ct)).Any(branch => "refs/heads/" + branch.Name == head))
        {
            await git.RunAsync(["--git-dir", path, "symbolic-ref", "HEAD", head], ct);
        }

        await reader.FixHeadAsync(path, ct);
        return null;
    }

    /// <summary>A pack that git was not allowed to finish.</summary>
    private void RemoveRemains(string path)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(path, "objects", "pack"), "tmp_*"))
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Remains of an import in {Path} could not be deleted", path);
        }
    }
}
