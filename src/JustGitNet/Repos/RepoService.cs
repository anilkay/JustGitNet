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
    AuditLog audit,
    TimeProvider time,
    ILogger<RepoService> logger)
{
    public const int MaxDescriptionLength = 200;

    private const string BadName = "Repo adı 1-100 karakter olmalı, harf (a-z) veya rakamla başlamalı; nokta, tire ve alt çizgi içerebilir, .git ile bitemez.";

    public string PathOf(int repoId) => Path.Combine(options.Value.ReposPath, $"{repoId}.git");

    public async Task<(OpResult Result, Repository? Repo)> CreateAsync(User owner, string name)
    {
        if (!Names.IsValidRepoName(name))
        {
            return (OpResult.Invalid(BadName), null);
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

            await audit.WriteAsync("repoyu oluşturdu", owner, repo.Id);
            await transaction.CommitAsync();
        }
        catch
        {
            db.Entry(repo).State = EntityState.Detached;
            await GitFolder.DeleteAsync(path, logger);
            throw;
        }

        logger.LogInformation("{Actor} created repository {Repo} ({Id})", owner.Username, name, repo.Id);
        return (OpResult.Ok, repo);
    }

    /// <summary>Sets the name and the description. With a new name the old address leads nowhere.</summary>
    public async Task<OpResult> DescribeAsync(User actor, int repoId, string name, string description)
    {
        if (await RefuseAsync(actor, repoId) is { } refusal)
        {
            return refusal;
        }

        if (!Names.IsValidRepoName(name))
        {
            return OpResult.Invalid(BadName);
        }

        if (description.Length > MaxDescriptionLength || description.Any(char.IsControl))
        {
            return OpResult.Invalid($"Açıklama tek satır ve en fazla {MaxDescriptionLength} karakter olabilir.");
        }

        // The write lock taken here makes the check below final.
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (await db.Repositories.AnyAsync(r => r.Id != repoId && r.Name == name && r.OwnerId == db.Repositories.Single(own => own.Id == repoId).OwnerId))
        {
            return OpResult.Invalid("Repo sahibinin bu adda başka bir reposu var.");
        }

        var old = await db.Repositories.AsNoTracking().Include(r => r.Owner).SingleAsync(r => r.Id == repoId);
        await db.Repositories.Where(r => r.Id == repoId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Name, name).SetProperty(r => r.Description, description));
        if (old.Name != name)
        {
            await audit.WriteAsync($"reponun adını {name} yaptı", actor, repoId, $"{old.Owner.Username}/{old.Name}");
        }

        if (old.Description != description)
        {
            await audit.WriteAsync("reponun açıklamasını değiştirdi", actor, repoId);
        }

        await transaction.CommitAsync();
        logger.LogInformation("{Actor} described repository {Id} as {Repo}", actor.Username, repoId, name);
        return OpResult.Ok;
    }

    /// <summary>An archived repository can be read as before, but nobody can push to it.</summary>
    public async Task<OpResult> SetArchivedAsync(User actor, int repoId, bool value)
    {
        if (await RefuseAsync(actor, repoId) is { } refusal)
        {
            return refusal;
        }

        if (await db.Repositories.Where(r => r.Id == repoId && r.IsArchived != value).ExecuteUpdateAsync(set => set.SetProperty(r => r.IsArchived, value)) == 0)
        {
            return OpResult.Ok;
        }

        await audit.WriteAsync(value ? "repoyu arşivledi" : "repoyu arşivden çıkardı", actor, repoId);
        logger.LogInformation("{Actor} set archived of repository {Id} to {Value}", actor.Username, repoId, value);
        return OpResult.Ok;
    }

    private async Task<OpResult?> RefuseAsync(User actor, int repoId) =>
        await access.FindAsync(actor, repoId) is not { } found ? OpResult.NotFound : found.Level != RepoLevel.Full ? OpResult.Forbidden : null;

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
        await audit.WriteAsync("repoyu sildi", actor, repoName: fullName);
        await GitFolder.DeleteAsync(PathOf(repoId), logger);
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
}
