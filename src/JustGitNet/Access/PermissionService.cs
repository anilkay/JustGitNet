using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Access;

/// <summary>Changes who may do what in a repository. Every method checks the acting user itself.</summary>
public sealed class PermissionService(AppDbContext db, AccessService access, AuditLog audit, ILogger<PermissionService> logger)
{
    private const string NeedsWriteAccess = "Bu kullanıcının yazma izni yok.";

    /// <summary>Gives a user the level, or removes the user when it is null.</summary>
    public Task<OpResult> SetAccessAsync(User actor, int repoId, string username, AccessLevel? level) =>
        ChangeAsync(actor, repoId, adminOnly: false, async repo =>
        {
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Username == username);
            if (user is null)
            {
                return OpResult.Invalid("Bu adda bir kullanıcı yok.");
            }

            if (user.Id == repo.OwnerId)
            {
                return OpResult.Invalid("Repo sahibi zaten tam yetkili.");
            }

            var grant = await db.RepositoryAccess.FindAsync(repoId, user.Id);
            var before = grant?.Level;
            if (level is null)
            {
                if (grant is not null)
                {
                    db.Remove(grant);
                }
            }
            else if (grant is not null)
            {
                grant.Level = level.Value;
            }
            else if (user.IsActive)
            {
                db.Add(new RepositoryAccess { RepositoryId = repoId, UserId = user.Id, Level = level.Value });
            }
            else
            {
                return OpResult.Invalid("Bu kullanıcı devre dışı.");
            }

            if (level != AccessLevel.Write)
            {
                // Everything that rests on write access goes with it and must be given again.
                if (grant is not null)
                {
                    grant.CanForce = false;
                }

                await db.BranchRuleUsers
                    .Where(entry => entry.UserId == user.Id
                        && db.BranchRules.Any(rule => rule.Id == entry.BranchRuleId && rule.RepositoryId == repoId))
                    .ExecuteDeleteAsync();
            }

            if (level != before)
            {
                await RecordAsync(actor, repo, level switch
                {
                    null => $"{user.Username} kullanıcısının erişimini kaldırdı",
                    AccessLevel.Write => $"{user.Username} kullanıcısına yazma izni verdi",
                    _ => $"{user.Username} kullanıcısına okuma izni verdi",
                });
            }

            Log(actor, repo, "access of {Target} set to {Level}", user.Username, level?.ToString() ?? "none");
            return OpResult.Ok;
        });

    /// <summary>Allows force pushes and branch deletion wherever no branch rule applies.</summary>
    public Task<OpResult> SetForceAsync(User actor, int repoId, int userId, bool value) =>
        ChangeAsync(actor, repoId, adminOnly: true, async repo =>
        {
            var grant = await db.RepositoryAccess.FindAsync(repoId, userId);
            if (grant is not { Level: AccessLevel.Write })
            {
                return OpResult.Invalid(NeedsWriteAccess);
            }

            if (grant.CanForce != value)
            {
                await RecordAsync(actor, repo, $"{await NameOfAsync(userId)} kullanıcısının force yetkisini {(value ? "açtı" : "kapattı")}");
            }

            grant.CanForce = value;
            Log(actor, repo, "force of user {Target} set to {Value}", userId, value);
            return OpResult.Ok;
        });

    /// <summary>Restricts matching branches to the users listed in the rule. The branch need not exist.</summary>
    public Task<OpResult> AddRuleAsync(User actor, int repoId, string pattern) =>
        ChangeAsync(actor, repoId, adminOnly: false, async repo =>
        {
            if (!BranchPattern.IsValid(pattern))
            {
                return OpResult.Invalid(
                    "Geçersiz branch adı. Tam ad (main) ya da sonunda tek bir * olan bir başlangıç (release/*) yazın.");
            }

            // Compared here because SQLite ignores case for ASCII letters only.
            var existing = await db.BranchRules.Where(r => r.RepositoryId == repoId).Select(r => r.Pattern).ToListAsync();
            if (existing.Contains(pattern, StringComparer.OrdinalIgnoreCase))
            {
                return OpResult.Invalid("Bu branch için zaten bir kural var.");
            }

            db.Add(new BranchRule { RepositoryId = repoId, Pattern = pattern });
            await RecordAsync(actor, repo, $"{pattern} branch kuralını ekledi");
            Log(actor, repo, "rule {Pattern} added", pattern);
            return OpResult.Ok;
        });

    public Task<OpResult> RemoveRuleAsync(User actor, int repoId, int ruleId) =>
        ChangeRuleAsync(actor, repoId, ruleId, adminOnly: false, async (repo, rule) =>
        {
            db.Remove(rule);
            await RecordAsync(actor, repo, $"{rule.Pattern} branch kuralını kaldırdı");
            Log(actor, repo, "rule {Pattern} removed", rule.Pattern);
            return OpResult.Ok;
        });

    public Task<OpResult> SetRuleUserAsync(User actor, int repoId, int ruleId, int userId, bool listed) =>
        ChangeRuleAsync(actor, repoId, ruleId, adminOnly: false, async (repo, rule) =>
        {
            var entry = await db.BranchRuleUsers.FindAsync(ruleId, userId);
            if (listed && entry is null)
            {
                if (!await db.RepositoryAccess.AnyAsync(a =>
                    a.RepositoryId == repoId && a.UserId == userId && a.Level == AccessLevel.Write))
                {
                    return OpResult.Invalid(NeedsWriteAccess);
                }

                db.Add(new BranchRuleUser { BranchRuleId = ruleId, UserId = userId });
                await RecordAsync(actor, repo, $"{await NameOfAsync(userId)} kullanıcısını {rule.Pattern} kuralına ekledi");
            }
            else if (!listed && entry is not null)
            {
                db.Remove(entry);
                await RecordAsync(actor, repo, $"{await NameOfAsync(userId)} kullanıcısını {rule.Pattern} kuralından çıkardı");
            }

            Log(actor, repo, "rule {Pattern}: user {Target} listed set to {Value}", rule.Pattern, userId, listed);
            return OpResult.Ok;
        });

    public Task<OpResult> SetRuleForceAsync(User actor, int repoId, int ruleId, int userId, bool value) =>
        ChangeRuleAsync(actor, repoId, ruleId, adminOnly: true, async (repo, rule) =>
        {
            if (await db.BranchRuleUsers.FindAsync(ruleId, userId) is not { } entry)
            {
                return OpResult.Invalid("Bu kullanıcı kuralda yok.");
            }

            if (entry.CanForce != value)
            {
                await RecordAsync(actor, repo, $"{await NameOfAsync(userId)} kullanıcısının {rule.Pattern} kuralındaki force yetkisini {(value ? "açtı" : "kapattı")}");
            }

            entry.CanForce = value;
            Log(actor, repo, "rule {Pattern}: force of user {Target} set to {Value}", rule.Pattern, userId, value);
            return OpResult.Ok;
        });

    /// <param name="approvals">Null if commits may be pushed to such a branch without a pull request.</param>
    /// <param name="checks">The names of the checks that must pass as well, one on each line; null leaves them as they are.</param>
    public Task<OpResult> SetRuleApprovalsAsync(User actor, int repoId, int ruleId, int? approvals, string? checks = null) =>
        ChangeRuleAsync(actor, repoId, ruleId, adminOnly: false, async (repo, rule) =>
        {
            if (approvals is < 0 or > BranchPattern.MaxApprovals)
            {
                return OpResult.Invalid($"En çok {BranchPattern.MaxApprovals} onay istenebilir.");
            }

            var names = (checks ?? rule.Checks).ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.Ordinal).ToList();
            if (names.Count > BranchPattern.MaxChecks || names.Exists(name => name.Length > CheckService.MaxNameLength || name.Any(char.IsControl)))
            {
                return OpResult.Invalid($"En çok {BranchPattern.MaxChecks} kontrol istenebilir. Her satıra bir ad yazın; bir ad en fazla {CheckService.MaxNameLength} karakter olabilir.");
            }

            if (approvals is null && names.Count > 0 && string.Join('\n', names) != rule.Checks)
            {
                return OpResult.Invalid("Kontroller yalnızca PR'larda aranır. Önce \"Yalnızca PR ile\" seçeneklerinden birini seçin.");
            }

            // Pushing is allowed again, so there is nothing left that they could stand in the way of.
            var wanted = approvals is null ? "" : string.Join('\n', names);
            if (rule.Checks != wanted)
            {
                await RecordAsync(actor, repo, wanted.Length == 0
                    ? $"{rule.Pattern} kuralında kontrol şartını kaldırdı"
                    : $"{rule.Pattern} kuralında şu kontrolleri zorunlu yaptı: {string.Join(", ", names)}");
                rule.Checks = wanted;
            }

            if (rule.Approvals != approvals)
            {
                await RecordAsync(actor, repo, approvals switch
                {
                    null => $"{rule.Pattern} kuralında doğrudan push'a izin verdi",
                    0 => $"{rule.Pattern} kuralında PR'ı zorunlu yaptı",
                    { } count => $"{rule.Pattern} kuralında PR'ı ve {count} onayı zorunlu yaptı",
                });
            }

            rule.Approvals = approvals;
            Log(actor, repo, "rule {Pattern}: approvals set to {Value}", rule.Pattern, approvals);
            return OpResult.Ok;
        });

    private Task<OpResult> ChangeRuleAsync(
        User actor, int repoId, int ruleId, bool adminOnly, Func<Repository, BranchRule, Task<OpResult>> change) =>
        ChangeAsync(actor, repoId, adminOnly, async repo =>
            await db.BranchRules.SingleOrDefaultAsync(r => r.Id == ruleId && r.RepositoryId == repoId) is { } rule
                ? await change(repo, rule)
                : OpResult.NotFound);

    private async Task<OpResult> ChangeAsync(User actor, int repoId, bool adminOnly, Func<Repository, Task<OpResult>> change)
    {
        // The write lock keeps what was checked true until it is saved.
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (await access.FindAsync(actor, repoId) is not { } found)
        {
            return OpResult.NotFound;
        }

        if (found.Level != RepoLevel.Full || (adminOnly && !actor.IsAdmin))
        {
            return OpResult.Forbidden;
        }

        var result = await change(found.Repo);
        if (result.Status == OpStatus.Ok)
        {
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        return result;
    }

    private Task RecordAsync(User actor, Repository repo, string text) =>
        audit.AddAsync(text, actor, repo.Id, $"{repo.Owner.Username}/{repo.Name}");

    private Task<string> NameOfAsync(int userId) => db.Users.Where(u => u.Id == userId).Select(u => u.Username).SingleAsync();

    private void Log(User actor, Repository repo, string message, params object?[] values)
    {
#pragma warning disable CA2254 // The template is a constant at every call site.
        logger.LogInformation("{Actor} changed {Owner}/{Repo}: " + message, [actor.Username, repo.Owner.Username, repo.Name, .. values]);
#pragma warning restore CA2254
    }
}
