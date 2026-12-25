using JustGitNet.Data;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Accounts;

public sealed record AuditPage(IReadOnlyList<AuditEntry> Entries, bool HasNext);

/// <summary>
/// Who changed accounts, tokens, permissions and settings, for admins to read. What is pushed has a record of its own. The
/// texts are the end of a sentence that begins with the user's name, and never have a secret in them.
/// </summary>
public sealed class AuditLog(AppDbContext db, IHttpContextAccessor http, TimeProvider time)
{
    public const int PageSize = 50;

    /// <summary>Is saved together with the change it tells of. Without an actor it was the user of this request, or a command on the server.</summary>
    public async Task AddAsync(string text, User? actor = null, int? repoId = null, string? repoName = null)
    {
        if (repoId is not null)
        {
            repoName ??= await db.Repositories.Where(r => r.Id == repoId).Select(r => r.Owner.Username + "/" + r.Name).SingleOrDefaultAsync();
        }

        db.Add(new AuditEntry { At = time.GetUtcNow(), Actor = (actor ?? http.HttpContext?.FindCurrentUser())?.Username, RepoName = repoName, Text = text });
    }

    /// <summary>For a change that is already saved.</summary>
    public async Task WriteAsync(string text, User? actor = null, int? repoId = null, string? repoName = null)
    {
        await AddAsync(text, actor, repoId, repoName);
        await db.SaveChangesAsync();
    }

    /// <summary>One page, counted from 1, the newest first. A search finds names of users and repositories, and words of the texts.</summary>
    public async Task<AuditPage> ReadAsync(string? search, int page, CancellationToken ct = default)
    {
        var skip = (page - 1L) * PageSize;
        if (skip > int.MaxValue)
        {
            return new AuditPage([], HasNext: false);
        }

        var entries = db.AuditEntries.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            // In the search these are characters like any other.
            var pattern = $"%{search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            entries = entries.Where(e =>
                EF.Functions.Like(e.Actor!, pattern, "\\") || EF.Functions.Like(e.RepoName!, pattern, "\\") || EF.Functions.Like(e.Text, pattern, "\\"));
        }

        var found = await entries.OrderByDescending(e => e.Id).Skip((int)skip).Take(PageSize + 1).ToListAsync(ct);
        return new AuditPage([.. found.Take(PageSize)], HasNext: found.Count > PageSize);
    }
}
