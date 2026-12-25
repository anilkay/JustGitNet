using System.Security.Cryptography;
using System.Text;
using JustGitNet.Access;
using JustGitNet.Data;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Accounts;

/// <summary>Whom a token stands for, the only repository it opens if it is limited to one, and whether it is limited to reading.</summary>
/// <param name="CanComment">Whether an agent may comment on pull requests with it.</param>
/// <param name="Name">What the user called it.</param>
public sealed record TokenLogin(User User, int? RepositoryId, bool IsReadOnly, bool CanComment, string Name)
{
    public bool Covers(Repository repo) => RepositoryId is null || RepositoryId == repo.Id;
}

/// <summary>
/// Tokens that users create for themselves. They are the only thing git and agents may use, and open nothing else. Attempts are not limited: a token cannot be guessed, and no password is checked here.
/// </summary>
public sealed class AccessTokenService(AppDbContext db, AccessService access, AuditLog audit, TimeProvider time, ILogger<AccessTokenService> logger)
{
    public const int MaxPerUser = 50;
    public const int MaxNameLength = 50;

    // Marks the text as one of our tokens, so that people and secret scanners recognize it.
    private const string Prefix = "jgn_";
    private const string Characters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    private const int RandomLength = 40;

    private static readonly TimeSpan LastUsedPrecision = TimeSpan.FromMinutes(1);

    /// <summary>The returned token cannot be read again later.</summary>
    public async Task<(OpResult Result, string? Token)> CreateAsync(User user, string name, int? repositoryId = null, bool isReadOnly = false, bool canComment = false)
    {
        name = name.Trim();
        if (name.Length is 0 or > MaxNameLength)
        {
            return (OpResult.Invalid($"Token adı 1-{MaxNameLength} karakter olmalı."), null);
        }

        if (await db.AccessTokens.CountAsync(t => t.UserId == user.Id) >= MaxPerUser)
        {
            return (OpResult.Invalid($"En fazla {MaxPerUser} token'ınız olabilir. Önce kullanmadığınız birini iptal edin."), null);
        }

        if (repositoryId is { } id && await access.FindAsync(user, id) is null)
        {
            return (OpResult.Invalid("Repo bulunamadı veya erişim izniniz yok."), null);
        }

        var token = Prefix + RandomNumberGenerator.GetString(Characters, RandomLength);
        var entry = new AccessToken
        {
            UserId = user.Id,
            RepositoryId = repositoryId,
            IsReadOnly = isReadOnly,
            CanComment = isReadOnly && canComment,
            Name = name,
            Hash = HashOf(token),
            CreatedAt = time.GetUtcNow(),
        };
        db.AccessTokens.Add(entry);
        await audit.AddAsync($"“{name}” adlı token'ı oluşturdu ({(repositoryId is null ? "bütün repolar" : "tek repo")}{(!isReadOnly ? "" : canComment ? ", okuma ve yorum" : ", salt okunur")})", user, repositoryId);
        await db.SaveChangesAsync();
        logger.LogInformation("Access token {TokenId} created for {Username} (repository: {RepositoryId}, read-only: {IsReadOnly})", entry.Id, user.Username, repositoryId, isReadOnly);
        return (OpResult.Ok, token);
    }

    public async Task<IReadOnlyList<AccessToken>> ListAsync(int userId, CancellationToken ct = default) =>
        await db.AccessTokens.AsNoTracking().Include(t => t.Repository!.Owner).Where(t => t.UserId == userId).OrderByDescending(t => t.Id).ToListAsync(ct);

    /// <summary>Does nothing when the token is already gone or belongs to someone else.</summary>
    public async Task RevokeAsync(int userId, int tokenId)
    {
        if (await db.AccessTokens.Include(t => t.Repository!.Owner).SingleOrDefaultAsync(t => t.Id == tokenId && t.UserId == userId) is not { } token)
        {
            return;
        }

        if (await db.AccessTokens.Where(t => t.Id == tokenId).ExecuteDeleteAsync() > 0)
        {
            db.Entry(token).State = EntityState.Detached;
            await audit.WriteAsync($"“{token.Name}” adlı token'ı iptal etti", await db.Users.FindAsync(userId), token.RepositoryId);
            logger.LogInformation("Access token {TokenId} of user {UserId} revoked", tokenId, userId);
        }
    }

    /// <summary>Null unless the token belongs to an active user with this name.</summary>
    public Task<TokenLogin?> LoginAsync(string username, string token, CancellationToken ct = default) =>
        LoginAsync(token, db.Users.Where(u => u.Username == username), ct);

    /// <summary>Null unless the token belongs to an active user. For protocols that do not send a name.</summary>
    public Task<TokenLogin?> LoginAsync(string token, CancellationToken ct = default) => LoginAsync(token, db.Users, ct);

    private async Task<TokenLogin?> LoginAsync(string token, IQueryable<User> users, CancellationToken ct)
    {
        // A fast hash is enough: unlike a password, a token is too random to guess.
        var hash = HashOf(token);
        var found = await db.AccessTokens.AsNoTracking()
            .Where(t => t.Hash == hash)
            .Join(users.Where(u => u.IsActive), t => t.UserId, u => u.Id, (Token, User) => new { Token, User })
            .SingleOrDefaultAsync(ct);
        if (found is null)
        {
            return null;
        }

        // Git asks several times for one operation, so not every request is written down.
        var now = time.GetUtcNow();
        if (found.Token.LastUsedAt is not { } last || now - last >= LastUsedPrecision)
        {
            await db.AccessTokens.Where(t => t.Id == found.Token.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.LastUsedAt, now), ct);
        }

        return new TokenLogin(found.User, found.Token.RepositoryId, found.Token.IsReadOnly, !found.Token.IsReadOnly || found.Token.CanComment, found.Token.Name);
    }

    private static string HashOf(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
