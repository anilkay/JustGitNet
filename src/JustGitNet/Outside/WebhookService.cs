using System.Security.Cryptography;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Outside;

/// <summary>Adds and removes the addresses that hear of each push. Every method checks the acting user itself.</summary>
public sealed class WebhookService(
    AppDbContext db, AccessService access, SecretBox box, JobQueue jobs, WebhookPayloads payloads, AuditLog audit, TimeProvider time, ILogger<WebhookService> logger)
{
    public const int MaxPerRepo = 10;

    private const string Characters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    private const int SecretLength = 40;

    /// <summary>With their whole addresses in Url, as far as they can still be read. None for a user who may not change them.</summary>
    public async Task<IReadOnlyList<Webhook>> ListAsync(User actor, int repoId, CancellationToken ct = default)
    {
        if (await RefuseAsync(actor, repoId) is not null)
        {
            return [];
        }

        var hooks = await db.Webhooks.AsNoTracking().Where(h => h.RepositoryId == repoId).OrderBy(h => h.Id).ToListAsync(ct);
        hooks.ForEach(hook => hook.Url = AddressOf(hook, box) ?? hook.Url);
        return hooks;
    }

    /// <summary>The whole address; null if it was encrypted with a key that is gone.</summary>
    public static string? AddressOf(Webhook hook, SecretBox box) => hook.ProtectedUrl is { } closed ? box.Open(closed) : hook.Url;

    /// <summary>Encrypts the addresses from before that was done.</summary>
    public static async Task CloseOldAsync(AppDbContext db, SecretBox box, CancellationToken ct)
    {
        foreach (var hook in await db.Webhooks.Where(h => h.ProtectedUrl == null).ToListAsync(ct))
        {
            (hook.Url, hook.ProtectedUrl) = Split(new Uri(hook.Url), box);
        }

        await db.SaveChangesAsync(ct);
    }

    private static (string Server, string Closed) Split(Uri address, SecretBox box) => (address.GetLeftPart(UriPartial.Authority) + "/", box.Close(address.AbsoluteUri));

    /// <summary>The secret signs every message, so that the receiver can tell who sent it. It is shown once.</summary>
    public async Task<(OpResult Result, string? Secret)> AddAsync(User actor, int repoId, string? url)
    {
        if (await RefuseAsync(actor, repoId) is { } refusal)
        {
            return (refusal, null);
        }

        var (address, error) = OutsideGuard.Parse(url);
        if (address is null)
        {
            return (OpResult.Invalid(error!), null);
        }

        if (await db.Webhooks.CountAsync(h => h.RepositoryId == repoId) >= MaxPerRepo)
        {
            return (OpResult.Invalid($"Bir reponun en fazla {MaxPerRepo} webhook'u olabilir."), null);
        }

        var secret = RandomNumberGenerator.GetString(Characters, SecretLength);
        var (server, closed) = Split(address, box);
        var hook = new Webhook { RepositoryId = repoId, Url = server, ProtectedUrl = closed, ProtectedSecret = box.Close(secret), CreatedAt = time.GetUtcNow() };
        db.Add(hook);
        await audit.AddAsync($"{address.Host} adresine webhook ekledi", actor, repoId);
        await db.SaveChangesAsync();

        // Only the host: the rest of such an address is often a secret itself.
        logger.LogInformation("{Actor} added webhook {Id} to {Host} for repository {Repo}", actor.Username, hook.Id, address.Host, repoId);
        return (OpResult.Ok, secret);
    }

    public async Task<OpResult> RemoveAsync(User actor, int repoId, int webhookId)
    {
        if (await RefuseAsync(actor, repoId) is { } refusal)
        {
            return refusal;
        }

        var url = await db.Webhooks.Where(h => h.Id == webhookId && h.RepositoryId == repoId).Select(h => h.Url).SingleOrDefaultAsync();
        if (await db.Webhooks.Where(h => h.Id == webhookId && h.RepositoryId == repoId).ExecuteDeleteAsync() > 0)
        {
            await audit.WriteAsync($"{new Uri(url!).Host} adresindeki webhook'u kaldırdı", actor, repoId);
            logger.LogInformation("{Actor} removed webhook {Id} of repository {Repo}", actor.Username, webhookId, repoId);
        }

        return OpResult.Ok;
    }

    /// <summary>Sends a message without a push.</summary>
    public async Task<OpResult> TryAsync(User actor, int repoId, int webhookId, string address)
    {
        if (await RefuseAsync(actor, repoId) is { } refusal)
        {
            return refusal;
        }

        if (!await db.Webhooks.AnyAsync(h => h.Id == webhookId && h.RepositoryId == repoId)
            || await payloads.WritePingAsync(repoId, actor.Username, address, CancellationToken.None) is not { } body)
        {
            return OpResult.NotFound;
        }

        WebhookSender.Queue(jobs, webhookId, "ping", body);
        return OpResult.Ok;
    }

    private async Task<OpResult?> RefuseAsync(User actor, int repoId) =>
        await access.FindAsync(actor, repoId) is not { } found ? OpResult.NotFound : found.Level != RepoLevel.Full ? OpResult.Forbidden : null;
}
