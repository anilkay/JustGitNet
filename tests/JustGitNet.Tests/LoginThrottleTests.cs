using System.Net;
using JustGitNet.Accounts;

namespace JustGitNet.Tests;

public class LoginThrottleTests
{
    private static readonly IPAddress Home = IPAddress.Parse("203.0.113.1");
    private static readonly IPAddress Office = IPAddress.Parse("203.0.113.2");

    private readonly ManualTime _time = new();
    private readonly LoginThrottle _throttle;

    public LoginThrottleTests() => _throttle = new LoginThrottle(_time);

    private void Fail(int times)
    {
        for (var i = 0; i < times; i++)
        {
            _throttle.RecordFailure("ali", Home);
        }
    }

    [Fact]
    public void Blocks_after_the_fifth_failure()
    {
        Fail(4);
        Assert.False(_throttle.IsBlocked("ali", Home));

        Fail(1);
        Assert.True(_throttle.IsBlocked("ali", Home));
    }

    [Fact]
    public void Username_case_does_not_give_a_fresh_counter()
    {
        Fail(5);
        Assert.True(_throttle.IsBlocked("ALI", Home));
    }

    [Fact]
    public void Other_users_and_addresses_are_unaffected()
    {
        Fail(5);
        Assert.False(_throttle.IsBlocked("ali", Office));
        Assert.False(_throttle.IsBlocked("veli", Home));
        Assert.False(_throttle.IsBlocked("ali", null));
    }

    [Fact]
    public void Opens_again_fifteen_minutes_after_the_block_started()
    {
        Fail(5);
        _time.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));
        Assert.True(_throttle.IsBlocked("ali", Home));

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(_throttle.IsBlocked("ali", Home));
        Fail(4);
        Assert.False(_throttle.IsBlocked("ali", Home));
    }

    [Fact]
    public void Old_failures_do_not_add_up_with_new_ones()
    {
        Fail(4);
        _time.Advance(TimeSpan.FromMinutes(15));
        Fail(4);
        Assert.False(_throttle.IsBlocked("ali", Home));
    }

    [Fact]
    public void Reset_clears_the_counter()
    {
        Fail(4);
        _throttle.Reset("ali", Home);
        Fail(4);
        Assert.False(_throttle.IsBlocked("ali", Home));
    }
}

public sealed class ManualTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
