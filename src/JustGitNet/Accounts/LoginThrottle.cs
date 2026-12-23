using System.Net;

namespace JustGitNet.Accounts;

/// <summary>
/// Refuses further attempts for a username and address pair after repeated failures. The web pages
/// and git share it. It lives in memory only, so a restart clears it.
/// </summary>
public sealed class LoginThrottle(TimeProvider time)
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly Dictionary<(string Username, IPAddress? Ip), Counter> _counters = [];
    private readonly Lock _lock = new();
    private DateTimeOffset _nextCleanup;

    public bool IsBlocked(string username, IPAddress? ip)
    {
        lock (_lock)
        {
            return _counters.TryGetValue(Key(username, ip), out var counter)
                && counter.Failures >= MaxFailures
                && time.GetUtcNow() < counter.ExpiresAt;
        }
    }

    public void RecordFailure(string username, IPAddress? ip)
    {
        var now = time.GetUtcNow();
        var key = Key(username, ip);
        lock (_lock)
        {
            RemoveExpired(now);
            var current = _counters.TryGetValue(key, out var counter) && now < counter.ExpiresAt
                ? counter
                : new Counter(0, now + Window);

            // The failure that starts the block also starts a full waiting period.
            var failures = current.Failures + 1;
            _counters[key] = new Counter(failures, failures == MaxFailures ? now + Window : current.ExpiresAt);
        }
    }

    public void Reset(string username, IPAddress? ip)
    {
        lock (_lock)
        {
            _counters.Remove(Key(username, ip));
        }
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        if (now < _nextCleanup)
        {
            return;
        }

        _nextCleanup = now + TimeSpan.FromMinutes(1);
        foreach (var (key, counter) in _counters)
        {
            if (now >= counter.ExpiresAt)
            {
                _counters.Remove(key);
            }
        }
    }

    private static (string, IPAddress?) Key(string username, IPAddress? ip) => (username.ToLowerInvariant(), ip);

    private readonly record struct Counter(int Failures, DateTimeOffset ExpiresAt);
}
