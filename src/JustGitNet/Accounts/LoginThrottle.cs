using System.Net;

namespace JustGitNet.Accounts;

/// <summary>
/// Refuses further attempts to log in after repeated failures: for a username from one address, and, since addresses can be
/// many or made up, for a username from everywhere and for an address with any username. The last two do not hold for an address from
/// where the user has logged in before; otherwise anybody could lock anybody out. It lives in memory only, so a restart clears it.
/// </summary>
public sealed class LoginThrottle(TimeProvider time)
{
    public const int MaxFailures = 5;
    public const int MaxFailuresPerUser = 100;
    public const int MaxFailuresPerAddress = 50;
    public const int MaxCounters = 20_000;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly Dictionary<Key, Counter> _counters = [];

    // The last one of each user.
    private readonly Dictionary<string, IPAddress> _homes = [];
    private readonly Lock _lock = new();
    private DateTimeOffset _nextCleanup;

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _counters.Count;
            }
        }
    }

    /// <param name="ip">Null if it is not known, or does not matter. Then only the attempts without one count.</param>
    public bool IsBlocked(string username, IPAddress? ip)
    {
        username = username.ToLowerInvariant();
        var now = time.GetUtcNow();
        lock (_lock)
        {
            var isHome = ip is not null && ip.Equals(_homes.GetValueOrDefault(username));
            return LimitsFor(username, ip).Take(isHome ? 1 : int.MaxValue)
                .Any(limit => _counters.TryGetValue(limit.Key, out var counter) && counter.Failures >= limit.Max && now < counter.ExpiresAt);
        }
    }

    public void RecordFailure(string username, IPAddress? ip)
    {
        var now = time.GetUtcNow();
        lock (_lock)
        {
            RemoveExpired(now);
            foreach (var (key, max) in LimitsFor(username.ToLowerInvariant(), ip))
            {
                var current = _counters.TryGetValue(key, out var counter) && now < counter.ExpiresAt
                    ? counter
                    : new Counter(0, now + Window);

                // The failure that starts the block also starts a full waiting period.
                var failures = current.Failures + 1;
                _counters[key] = new Counter(failures, failures == max ? now + Window : current.ExpiresAt);
            }
        }
    }

    public void RecordSuccess(string username, IPAddress? ip)
    {
        username = username.ToLowerInvariant();
        lock (_lock)
        {
            _counters.Remove(new Key(username, ip, IsWide: false));
            if (ip is not null)
            {
                _homes[username] = ip;
            }
        }
    }

    /// <summary>The narrowest first.</summary>
    private static IReadOnlyList<(Key Key, int Max)> LimitsFor(string username, IPAddress? ip)
    {
        var pair = (new Key(username, ip, IsWide: false), MaxFailures);
        return ip is null ? [pair] : [pair, (new Key(username, null, IsWide: true), MaxFailuresPerUser), (new Key(null, ip, IsWide: true), MaxFailuresPerAddress)];
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        var isFull = _counters.Count + 3 > MaxCounters;
        if (now < _nextCleanup && !isFull)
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

        if (_counters.Count + 3 > MaxCounters)
        {
            // Those with the fewest failures say the least.
            foreach (var (key, _) in _counters.OrderBy(item => item.Value.Failures).ThenBy(item => item.Value.ExpiresAt).Take(MaxCounters / 4).ToList())
            {
                _counters.Remove(key);
            }
        }
    }

    private readonly record struct Key(string? Username, IPAddress? Ip, bool IsWide);

    private readonly record struct Counter(int Failures, DateTimeOffset ExpiresAt);
}
