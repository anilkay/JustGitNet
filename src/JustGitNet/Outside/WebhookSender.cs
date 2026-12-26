using System.Net;
using System.Security.Cryptography;
using System.Text;
using JustGitNet.Data;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Outside;

/// <summary>Sends one message to one webhook and notes how it went.</summary>
public sealed class WebhookSender(AppDbContext db, IHttpClientFactory clients, SecretBox box, TimeProvider time, WebhookTiming timing, ILogger<WebhookSender> logger)
{
    public const string ClientName = "outside";

    /// <summary>The next message waits until this one has arrived or was given up, so that an older one never comes last.</summary>
    public static void Queue(JobQueue jobs, int webhookId, string name, string body)
    {
        var delivery = Guid.NewGuid().ToString();
        var attempt = 0;
        jobs.Add($"webhook:{webhookId}", (services, ct) =>
            services.GetRequiredService<WebhookSender>().SendAsync(webhookId, name, delivery, body, attempt++, ct));
    }

    /// <summary>Returns how long to wait before the next attempt, or null if there shall be none.</summary>
    public async Task<TimeSpan?> SendAsync(int webhookId, string name, string delivery, string body, int attempt, CancellationToken ct)
    {
        if (await db.Webhooks.AsNoTracking().SingleOrDefaultAsync(h => h.Id == webhookId, ct) is not { } hook)
        {
            return null;
        }

        var (status, error) = await TryAsync(hook, name, delivery, body, ct);
        var now = time.GetUtcNow();
        await db.Webhooks.Where(h => h.Id == webhookId).ExecuteUpdateAsync(
            set => set.SetProperty(h => h.LastSentAt, now).SetProperty(h => h.LastStatus, status).SetProperty(h => h.LastError, error), ct);
        if (error is null)
        {
            return null;
        }

        // Another attempt does not help against an answer such as "404" or "you may not".
        var isFinal = status is >= 300 and < 500 and not (int)HttpStatusCode.RequestTimeout and not (int)HttpStatusCode.TooManyRequests;
        if (!isFinal && attempt < timing.Pauses.Count)
        {
            return timing.Pauses[attempt];
        }

        logger.LogWarning("Webhook {Id} was not reached: {Error}", webhookId, error);
        return null;
    }

    private async Task<(int? Status, string? Error)> TryAsync(Webhook hook, string name, string delivery, string body, CancellationToken ct)
    {
        if (box.Open(hook.ProtectedSecret) is not { } secret || WebhookService.AddressOf(hook, box) is not { } address)
        {
            return (null, "Adres ya da imza anahtarı okunamıyor. Bir yedekten dönüldüyse webhook'u silip yeniden ekleyin.");
        }

        var content = Encoding.UTF8.GetBytes(body);
        using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new ByteArrayContent(content) };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Add("User-Agent", "JustGitNet");
        request.Headers.Add("X-GitHub-Event", name);
        request.Headers.Add("X-GitHub-Delivery", delivery);
        request.Headers.Add("X-Hub-Signature-256", "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), content)));
        try
        {
            using var response = await clients.CreateClient(ClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var status = (int)response.StatusCode;
            return (status, response.IsSuccessStatusCode ? null
                : status is >= 300 and < 400 ? $"Adres başka yere yönlendiriyor ({status}). Son adresi yazın."
                : $"Karşı taraf {status} yanıtı verdi.");
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or OutsideException or OperationCanceledException or IOException)
        {
            return (null, error is OutsideException ? error.Message
                : error.InnerException is OutsideException inner ? inner.Message
                : error is OperationCanceledException ? "Karşı taraf zamanında yanıt vermedi."
                : "Karşı tarafa bağlanılamadı.");
        }
    }
}

/// <summary>How long to wait before each new attempt.</summary>
public sealed class WebhookTiming
{
    public IReadOnlyList<TimeSpan> Pauses { get; set; } = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60)];
}
