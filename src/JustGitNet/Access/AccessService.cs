using JustGitNet.Data;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Access;

public enum RepoLevel
{
    Read,
    Write,

    /// <summary>The owner or an admin.</summary>
    Full,
}

public sealed record RepoAccess(Repository Repo, RepoLevel Level, bool CanForce);

public readonly record struct BranchRights(bool CanPush, bool CanForce)
{
    /// <summary>The user would have the right to push, but this branch takes commits through pull requests only.</summary>
    public bool OnlyByPull { get; init; }

    /// <summary>How many approvals such a pull request needs. Known to those without any right too; null if none is asked for.</summary>
    public int? Approvals { get; init; }

    /// <summary>The names of the checks that must have passed on what it brings, one on each line; null if Approvals is.</summary>
    public string? Checks { get; init; }

    public bool CanMerge => CanPush || OnlyByPull;
}

/// <summary>Answers what a user may do. The web pages and git both ask here, and nowhere else.</summary>
public sealed class AccessService(AppDbContext db)
{
    /// <summary>Null both for a missing repository and for one the user may not see.</summary>
    public async Task<RepoAccess?> FindAsync(User user, string owner, string repo, CancellationToken ct = default) =>
        (await QueryAsync(user, db.Repositories.Where(r => r.Owner.Username == owner && r.Name == repo), ct)).SingleOrDefault();

    public async Task<RepoAccess?> FindAsync(User user, int repoId, CancellationToken ct = default) =>
        (await QueryAsync(user, db.Repositories.Where(r => r.Id == repoId), ct)).SingleOrDefault();

    public async Task<IReadOnlyList<RepoAccess>> ListAsync(User user, CancellationToken ct = default) =>
        await QueryAsync(user, db.Repositories, ct);

    /// <summary>Everybody who may read the repository, by name.</summary>
    public async Task<IReadOnlyList<User>> ListReadersAsync(Repository repo, CancellationToken ct = default) =>
        await db.Users.AsNoTracking()
            .Where(u => u.IsActive && (u.IsAdmin || u.Id == repo.OwnerId || db.RepositoryAccess.Any(a => a.RepositoryId == repo.Id && a.UserId == u.Id)))
            .OrderBy(u => u.Username).ToListAsync(ct);

    /// <summary>Reads the rules once and returns the answer for any branch, existing or not.</summary>
    public async Task<Func<string, BranchRights>> BranchRightsAsync(User user, RepoAccess access, CancellationToken ct = default)
    {
        if (access.Repo.IsArchived)
        {
            return _ => default;
        }

        var rules = await db.BranchRules.AsNoTracking()
            .Include(r => r.Users.Where(u => u.UserId == user.Id))
            .Where(r => r.RepositoryId == access.Repo.Id)
            .ToListAsync(ct);
        return branch =>
        {
            var rule = BranchPattern.FindBest(rules, branch);
            var rights = (access.Level, rule) switch
            {
                (RepoLevel.Full, _) => new BranchRights(CanPush: true, CanForce: true),
                (RepoLevel.Write, null) => new BranchRights(CanPush: true, access.CanForce),
                (RepoLevel.Write, { Users: [var entry] }) => new BranchRights(CanPush: true, entry.CanForce),
                _ => default,
            };

            // This holds for the owner and admins too. They can change the rule, and then it is on record.
            return rule?.Approvals is { } approvals ? new BranchRights { OnlyByPull = rights.CanPush, Approvals = approvals, Checks = rule.Checks } : rights;
        };
    }

    private async Task<List<RepoAccess>> QueryAsync(User user, IQueryable<Repository> repos, CancellationToken ct)
    {
        var rows = await repos.AsNoTracking()
            .Select(repo => new
            {
                Repo = repo,
                repo.Owner,
                Grant = db.RepositoryAccess.SingleOrDefault(a => a.RepositoryId == repo.Id && a.UserId == user.Id),
            })
            .Where(row => user.IsAdmin || row.Repo.OwnerId == user.Id || row.Grant != null)
            .OrderBy(row => row.Repo.IsArchived)
            .ThenBy(row => row.Owner.Username)
            .ThenBy(row => row.Repo.Name)
            .ToListAsync(ct);

        return rows.ConvertAll(row =>
        {
            row.Repo.Owner = row.Owner;
            if (user.IsAdmin || row.Repo.OwnerId == user.Id)
            {
                return new RepoAccess(row.Repo, RepoLevel.Full, CanForce: true);
            }

            return row.Grant!.Level == AccessLevel.Write
                ? new RepoAccess(row.Repo, RepoLevel.Write, row.Grant.CanForce)
                : new RepoAccess(row.Repo, RepoLevel.Read, CanForce: false);
        });
    }
}
