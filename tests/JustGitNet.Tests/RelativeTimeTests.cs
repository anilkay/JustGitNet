using JustGitNet.Pages;

namespace JustGitNet.Tests;

public class RelativeTimeTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(-300, "az önce")] // a clock that runs ahead
    [InlineData(30, "az önce")]
    [InlineData(60, "1 dakika önce")]
    [InlineData(5 * 60, "5 dakika önce")]
    [InlineData(59 * 60 + 59, "59 dakika önce")]
    [InlineData(2 * 3600, "2 saat önce")]
    [InlineData(24 * 3600, "dün")]
    [InlineData(30 * 3600, "dün")]
    [InlineData(3 * 86400, "3 gün önce")]
    [InlineData(29 * 86400, "29 gün önce")]
    [InlineData(40 * 86400, "29.01.2026")]
    public void Describes_the_past(int secondsAgo, string expected) =>
        Assert.Equal(expected, RelativeTime.Format(Now.AddSeconds(-secondsAgo), Now));
}
