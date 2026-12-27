using System.Net;
using System.Threading.RateLimiting;

namespace JustGitNet.Accounts;

/// <summary>Keeps one user's programs from slowing down everybody else. Some requests wait for their turn, more are refused.</summary>
public abstract class CallLimiter : IAsyncDisposable
{
    private readonly PartitionedRateLimiter<int> _calls;

    /// <param name="together">How many of all users run at once. Whoever comes then waits, and keeps a place of their own meanwhile.</param>
    protected CallLimiter(int atOnce, int waiting, int? perMinute = null, int? together = null)
    {
        var room = PartitionedRateLimiter.Create<int, int>(user => RateLimitPartition.GetConcurrencyLimiter(user, _ => new ConcurrencyLimiterOptions
        {
            PermitLimit = atOnce, QueueLimit = waiting,
        }));
        if (together is { } all)
        {
            // Each user waits here with no more than may run for that user, so the line needs no end.
            room = PartitionedRateLimiter.CreateChained(room, PartitionedRateLimiter.Create<int, int>(_ => RateLimitPartition.GetConcurrencyLimiter(0, _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = all, QueueLimit = int.MaxValue,
            })));
        }

        _calls = perMinute is not { } count ? room : PartitionedRateLimiter.CreateChained(
            PartitionedRateLimiter.Create<int, int>(user => RateLimitPartition.GetTokenBucketLimiter(user, _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = count, TokensPerPeriod = count / 6, ReplenishmentPeriod = TimeSpan.FromSeconds(10), QueueLimit = 0,
            })),
            room);
    }

    public ValueTask<RateLimitLease> EnterAsync(int userId, CancellationToken ct) => _calls.AcquireAsync(userId, 1, ct);

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return _calls.DisposeAsync();
    }
}

/// <summary>
/// Says who came with a wrong token, but not each time: anybody can send any number of them. A token cannot be guessed, so there is
/// nothing else to stop.
/// </summary>
public sealed class TokenFailureLog(TimeProvider time, ILogger<TokenFailureLog> logger)
{
    public const int PerMinute = 30;

    private readonly Lock _lock = new();
    private DateTimeOffset _start;
    private int _count;

    public void Add(string what, IPAddress? from)
    {
        int leftOut, count;
        lock (_lock)
        {
            leftOut = 0;
            var now = time.GetUtcNow();
            if (now - _start >= TimeSpan.FromMinutes(1))
            {
                (leftOut, _start, _count) = (_count - PerMinute, now, 0);
            }

            count = ++_count;
        }

        if (leftOut > 0)
        {
            logger.LogWarning("{Count} more failed logins with a token were not written down", leftOut);
        }

        if (count <= PerMinute)
        {
            logger.LogWarning("{What} login failed from {Address}", what, from);
        }
    }
}
