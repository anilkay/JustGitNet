using JustGitNet.Data;
using JustGitNet.Git;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace JustGitNet.Outside;

/// <summary>Tells others about a push that has landed, after its user got the answer.</summary>
public sealed class PushEvents(JobQueue jobs, IHttpContextAccessor http, IOptions<AppOptions> options, ILogger<PushEvents> logger)
{
    /// <summary>One request is sent for each ref. A push of more, such as all old tags, would only flood the receiver.</summary>
    public const int MaxRefs = 20;

    public void Announce(User user, int repoId, IReadOnlyList<RefCommand> landed)
    {
        // Later there is no request to take it from.
        var address = http.HttpContext is { } context ? options.Value.AddressFor(context.Request) : options.Value.PublicUrl ?? "";
        var username = user.Username;
        jobs.Add($"push:{repoId}", async (services, ct) =>
        {
            await services.GetRequiredService<MirrorService>().RequestAsync(repoId, ct);
            var db = services.GetRequiredService<AppDbContext>();
            var hooks = await db.Webhooks.AsNoTracking().Where(h => h.RepositoryId == repoId).Select(h => h.Id).ToListAsync(ct);
            if (hooks.Count == 0)
            {
                return null;
            }

            if (landed.Count > MaxRefs)
            {
                logger.LogWarning("Webhooks of repository {Id} hear only of the first {Max} of {Count} refs in a push", repoId, MaxRefs, landed.Count);
            }

            // Written once, when the repository is as the push left it, and not when a slow receiver has its turn.
            var writer = services.GetRequiredService<WebhookPayloads>();
            foreach (var command in landed.Take(MaxRefs))
            {
                if (await writer.WriteAsync(repoId, username, address, command, ct) is { } body)
                {
                    hooks.ForEach(id => WebhookSender.Queue(jobs, id, "push", body));
                }
            }

            return null;
        });
    }
}
