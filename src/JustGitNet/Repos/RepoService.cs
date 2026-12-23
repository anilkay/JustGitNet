using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace JustGitNet.Repos;

/// <summary>
/// Creates and deletes repositories. A repository's folder is named after its record id, so no
/// name typed by a user ever becomes part of a path.
/// </summary>
public sealed class RepoService(
    AppDbContext db,
    AccessService access,
    GitRunner git,
    IOptions<AppOptions> options,
    TimeProvider time,
    ILogger<RepoService> logger)
{
    public string PathOf(int repoId) => Path.Combine(options.Value.ReposPath, $"{repoId}.git");

    public async Task<(OpResult Result, Repository? Repo)> CreateAsync(User owner, string name)
    {
        if (!Names.IsValidRepoName(name))
        {
            return (OpResult.Invalid(
                "Repo adı 1-100 karakter olmalı, harf (a-z) veya rakamla başlamalı; nokta, tire ve alt çizgi içerebilir, .git ile bitemez."), null);
        }

        // The write lock taken here makes the check below final.
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (await db.Repositories.AnyAsync(r => r.OwnerId == owner.Id && r.Name == name))
        {
            return (OpResult.Invalid("Bu adda bir reponuz var."), null);
        }

        var repo = new Repository { OwnerId = owner.Id, Name = name, CreatedAt = time.GetUtcNow() };
        db.Add(repo);
        await db.SaveChangesAsync();

        var path = PathOf(repo.Id);
        SetAsideLeftover(path);
        try
        {
            // An empty template leaves out the sample hooks.
            var result = await git.RunAsync(["init", "--quiet", "--bare", "--template=", "-b", "main", path]);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException($"git init failed: {result.Error.Trim()}");
            }

            await transaction.CommitAsync();
        }
        catch
        {
            db.Entry(repo).State = EntityState.Detached;
            await DeleteFolderAsync(path);
            throw;
        }

        logger.LogInformation("{Actor} created repository {Repo} ({Id})", owner.Username, name, repo.Id);
        return (OpResult.Ok, repo);
    }

    /// <summary>Deletes a repository for good. The confirmation must be its full name, "owner/repo".</summary>
    public async Task<OpResult> DeleteAsync(User actor, int repoId, string confirmation)
    {
        if (await access.FindAsync(actor, repoId) is not { Repo: var repo } found)
        {
            return OpResult.NotFound;
        }

        if (found.Level != RepoLevel.Full)
        {
            return OpResult.Forbidden;
        }

        var fullName = $"{repo.Owner.Username}/{repo.Name}";
        if (confirmation != fullName)
        {
            return OpResult.Invalid($"Silmek için {fullName} yazın.");
        }

        // The record goes first: from then on nobody can reach the folder.
        await db.Repositories.Where(r => r.Id == repoId).ExecuteDeleteAsync();
        await DeleteFolderAsync(PathOf(repoId));
        logger.LogInformation("{Actor} deleted repository {Repo} ({Id})", actor.Username, fullName, repoId);
        return OpResult.Ok;
    }

    /// <summary>
    /// A folder can already exist when an older database was restored next to newer repositories. It
    /// may hold someone's work, so it is neither handed to the new owner nor deleted.
    /// </summary>
    private void SetAsideLeftover(string path)
    {
        if (Directory.Exists(path))
        {
            var aside = $"{path}.orphan-{time.GetUtcNow().UtcTicks}";
            Directory.Move(path, aside);
            logger.LogWarning("{Path} belonged to no repository and was moved to {Aside}", path, aside);
        }
    }

    private async Task DeleteFolderAsync(string path)
    {
        const int attempts = 3;
        for (var attempt = 1; Directory.Exists(path); attempt++)
        {
            try
            {
                // git marks its objects read-only, and Windows refuses to delete such files.
                foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    if (file.IsReadOnly)
                    {
                        file.IsReadOnly = false;
                    }
                }

                Directory.Delete(path, recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A git process that is still serving a clone may hold a file open.
                if (attempt == attempts)
                {
                    logger.LogError(error, "{Path} could not be deleted; remove it by hand", path);
                    return;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt));
            }
        }
    }
}
