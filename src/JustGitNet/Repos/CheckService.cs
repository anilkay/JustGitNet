using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Repos;

/// <summary>What other programs, such as a build server, found out about commits. Nothing is run here.</summary>
public sealed class CheckService(AppDbContext db, RepoService repos, GitReader reader, TimeProvider time)
{
    public const int MaxNameLength = 100;
    public const int MaxTextLength = 200;
    public const int MaxLinkLength = 1000;

    /// <summary>How many different checks one commit can have.</summary>
    public const int MaxPerCommit = 50;

    /// <summary>
    /// Saves a result. A later one of the same name takes its place, but not that of somebody else: otherwise anybody who may push could turn
    /// what the build server has found into its opposite. The owner may, and so may anybody if it came from the one who pushed the commit, since that one counts for little.
    /// </summary>
    public async Task<OpResult> SaveAsync(
        User user, RepoAccess repo, string commit, string name, CheckState state, string text, string? link, CancellationToken ct = default)
    {
        if (repo.Level < RepoLevel.Write || repo.Repo.IsArchived)
        {
            return OpResult.Forbidden;
        }

        if (name.Length is 0 or > MaxNameLength || name.Any(char.IsControl))
        {
            return OpResult.Invalid($"The context must have 1 to {MaxNameLength} characters, without line breaks.");
        }

        if (link is not null && (link.Length > MaxLinkLength || !Uri.TryCreate(link, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
        {
            return OpResult.Invalid($"The target_url must be a complete http or https address of at most {MaxLinkLength} characters.");
        }

        // Only a commit with a page of its own can be found; and only by its whole id.
        if (await reader.FindCommitAsync(repos.PathOf(repo.Repo.Id), commit, ct) is not { } found || found.Info.Id != commit)
        {
            return OpResult.NotFound;
        }

        text = string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        if (text.Length > MaxTextLength)
        {
            text = GitReader.Shorten(text, MaxTextLength - 1);
        }

        // The write lock keeps two results of the same name apart.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var known = await db.CommitChecks.Where(c => c.RepositoryId == repo.Repo.Id && c.CommitId == commit).ToListAsync(ct);
        if (known.Find(c => c.Name == name) is not { } check)
        {
            if (known.Count >= MaxPerCommit)
            {
                return OpResult.Invalid($"A commit can have {MaxPerCommit} different contexts at most.");
            }

            check = new CommitCheck { RepositoryId = repo.Repo.Id, CommitId = commit, Name = name };
            db.Add(check);
        }
        else if (check.UserId != user.Id && repo.Level != RepoLevel.Full
            && !await db.PushedRefs.AnyAsync(r => r.Push.RepositoryId == repo.Repo.Id && r.NewId == commit && r.Push.UserId == check.UserId, ct))
        {
            return OpResult.Invalid("Another user has saved the result of this context. Only that user or the owner of the repository can replace it.");
        }

        (check.State, check.Text, check.Link, check.UserId, check.At) = (state, text, link, user.Id, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return OpResult.Ok;
    }

    /// <summary>The results of each of these commits, in the order of their names.</summary>
    public async Task<ILookup<string, CommitCheck>> ListAsync(int repoId, IReadOnlyCollection<string> commits, CancellationToken ct = default) =>
        (await db.CommitChecks.AsNoTracking().Include(c => c.User)
            .Where(c => c.RepositoryId == repoId && commits.Contains(c.CommitId)).OrderBy(c => c.Name).ToListAsync(ct))
        .ToLookup(c => c.CommitId);

    /// <summary>One word for all of them: the worst.</summary>
    public static CheckState Sum(IEnumerable<CommitCheck> checks) => checks.Max(c => c.State);
}
