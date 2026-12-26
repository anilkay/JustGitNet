using System.Net;
using JustGitNet.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Accounts;

public enum LoginStatus
{
    Success,
    Failed,
    Throttled,
}

public sealed record LoginResult(LoginStatus Status, User? User);

public sealed class AccountService(
    AppDbContext db,
    LoginThrottle throttle,
    IPasswordHasher<User> hasher,
    TimeProvider time,
    AuditLog audit,
    ILogger<AccountService> logger)
{
    public const int MinPasswordLength = 10;

    private const string PasswordTooShort = "Şifre en az 10 karakter olmalı.";
    private const string LastAdmin = "Son etkin yönetici devre dışı bırakılamaz.";
    private const string LastAdminRole = "Son etkin yöneticinin yetkisi alınamaz.";

    private static string? _decoyHash;

    /// <summary>For the web pages. Git takes access tokens only, see <see cref="AccessTokenService"/>.</summary>
    public async Task<LoginResult> LoginAsync(string username, string password, IPAddress? ip, CancellationToken ct = default)
    {
        username = username.ToLowerInvariant();
        if (!Names.IsValidUsername(username))
        {
            return Failed;
        }

        if (throttle.IsBlocked(username, ip))
        {
            logger.LogWarning("Login refused for {Username} from {Address}: too many failures", username, ip);
            return new LoginResult(LoginStatus.Throttled, null);
        }

        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Username == username, ct);

        // An unknown user costs as much time as a wrong password, so timing does not reveal who exists.
        var hash = user?.PasswordHash ?? (_decoyHash ??= hasher.HashPassword(null!, Guid.NewGuid().ToString()));
        var matches = hasher.VerifyHashedPassword(user!, hash, password) != PasswordVerificationResult.Failed;
        if (user is not { IsActive: true } || !matches)
        {
            throttle.RecordFailure(username, ip);
            logger.LogWarning("Login failed for {Username} from {Address}", username, ip);
            return Failed;
        }

        throttle.RecordSuccess(username, ip);
        return new LoginResult(LoginStatus.Success, user);
    }

    public async Task<OpResult> CreateAsync(string username, string password, bool isAdmin)
    {
        if (!Names.IsValidUsername(username))
        {
            return OpResult.Invalid(
                "Kullanıcı adı 1-39 karakter olmalı; küçük harf (a-z), rakam ve tire içerebilir, tireyle başlayıp bitemez. Bazı adlar ayrılmıştır.");
        }

        if (password.Length < MinPasswordLength)
        {
            return OpResult.Invalid(PasswordTooShort);
        }

        const string taken = "Bu kullanıcı adı kullanılıyor.";
        if (await db.Users.AnyAsync(u => u.Username == username))
        {
            return OpResult.Invalid(taken);
        }

        var user = new User
        {
            Username = username,
            PasswordHash = hasher.HashPassword(null!, password),
            SecurityStamp = NewStamp(),
            IsAdmin = isAdmin,
            IsActive = true,
            CreatedAt = time.GetUtcNow(),
        };
        db.Users.Add(user);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException error) when (error.IsUniqueViolation())
        {
            // Someone else took the name between the check and the insert.
            db.Entry(user).State = EntityState.Detached;
            return OpResult.Invalid(taken);
        }

        await audit.WriteAsync($"{username} kullanıcısını oluşturdu{(isAdmin ? " (yönetici)" : "")}");
        logger.LogInformation("User {Username} created (admin: {IsAdmin})", username, isAdmin);
        return OpResult.Ok;
    }

    public async Task<OpResult> ChangePasswordAsync(int userId, string current, string next)
    {
        if (await db.Users.FindAsync(userId) is not { } user)
        {
            return OpResult.NotFound;
        }

        // Wherever they come from: whoever got into a session shall not find out the password too.
        if (throttle.IsBlocked(user.Username, ip: null))
        {
            return OpResult.Invalid("Çok fazla hatalı deneme yapıldı. 15 dakika sonra yeniden deneyin.");
        }

        if (hasher.VerifyHashedPassword(user, user.PasswordHash, current) == PasswordVerificationResult.Failed)
        {
            throttle.RecordFailure(user.Username, ip: null);
            return OpResult.Invalid("Mevcut şifre hatalı.");
        }

        throttle.RecordSuccess(user.Username, ip: null);
        return await SetPasswordAsync(user, next, "kendi şifresini değiştirdi", user);
    }

    /// <summary>For an account that may be in the wrong hands, so its access tokens go too.</summary>
    public async Task<OpResult> ResetPasswordAsync(int userId, string next)
    {
        if (await db.Users.FindAsync(userId) is not { } user)
        {
            return OpResult.NotFound;
        }

        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await SetPasswordAsync(user, next, $"{user.Username} kullanıcısının şifresini sıfırladı", actor: null);
        if (result.Status == OpStatus.Ok)
        {
            await db.AccessTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync();
            await transaction.CommitAsync();
        }

        return result;
    }

    public Task<OpResult> SetAdminAsync(int userId, bool value) =>
        ChangeAsync(userId, LastAdminRole, value ? "kullanıcısını yönetici yaptı" : "kullanıcısının yöneticiliğini aldı", user => user.IsAdmin = value);

    public Task<OpResult> SetActiveAsync(int userId, bool value) =>
        ChangeAsync(userId, LastAdmin, value ? "kullanıcısını etkinleştirdi" : "kullanıcısını devre dışı bıraktı", user =>
        {
            user.IsActive = value;
            user.SecurityStamp = NewStamp();
        });

    public Task<bool> AnyUserAsync() => db.Users.AnyAsync();

    private static LoginResult Failed => new(LoginStatus.Failed, null);

    private static string NewStamp() => Guid.NewGuid().ToString("N");

    private async Task<OpResult> SetPasswordAsync(User user, string password, string text, User? actor)
    {
        if (password.Length < MinPasswordLength)
        {
            return OpResult.Invalid(PasswordTooShort);
        }

        user.PasswordHash = hasher.HashPassword(user, password);
        user.SecurityStamp = NewStamp();
        await audit.AddAsync(text, actor);
        await db.SaveChangesAsync();
        logger.LogInformation("Password of {Username} changed", user.Username);
        return OpResult.Ok;
    }

    /// <summary>Applies a change unless it would leave the application without an active admin.</summary>
    private async Task<OpResult> ChangeAsync(int userId, string lastAdminMessage, string what, Action<User> change)
    {
        // SQLite takes the write lock here, so two admins cannot remove each other at the same time.
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (await db.Users.FindAsync(userId) is not { } user)
        {
            return OpResult.NotFound;
        }

        await db.Entry(user).ReloadAsync();
        var wasActiveAdmin = user is { IsAdmin: true, IsActive: true };
        change(user);
        if (wasActiveAdmin
            && user is not { IsAdmin: true, IsActive: true }
            && !await db.Users.AnyAsync(u => u.Id != userId && u.IsAdmin && u.IsActive))
        {
            await db.Entry(user).ReloadAsync();
            return OpResult.Invalid(lastAdminMessage);
        }

        await audit.AddAsync($"{user.Username} {what}");
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        logger.LogInformation("User {Username} is now admin: {IsAdmin}, active: {IsActive}", user.Username, user.IsAdmin, user.IsActive);
        return OpResult.Ok;
    }
}
