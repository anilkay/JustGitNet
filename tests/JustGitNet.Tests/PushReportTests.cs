using System.Text;
using JustGitNet.Git;

namespace JustGitNet.Tests;

public class PushReportTests
{
    private static string Packet(string text) => $"{Encoding.UTF8.GetByteCount(text) + 4:x4}{text}";

    private static IReadOnlySet<string>? Read(string data, bool sideBand, int step = int.MaxValue)
    {
        var report = new PushReport(sideBand);
        foreach (var chunk in Encoding.UTF8.GetBytes(data).Chunk(step))
        {
            report.Listen(chunk);
        }

        return report.ReadLanded();
    }

    private static readonly string Plain =
        Packet("unpack ok\n") + Packet("ok refs/heads/main\n") + Packet("ng refs/heads/dev non-fast-forward\n") + Packet("ok refs/heads/iş\n") + "0000";

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(10_000)]
    public void Only_what_git_took_counts(int step)
    {
        Assert.Equal(["refs/heads/iş", "refs/heads/main"], Read(Plain, sideBand: false, step)!.Order(StringComparer.Ordinal));

        // Progress and the report's own packets may be cut anywhere.
        var banded = Packet("\u0002ok refs/heads/sahte\n") + Packet("\u0001" + Plain[..9]) + Packet("\u0002...") + Packet("\u0001" + Plain[9..]) + "0000";
        Assert.Equal(["refs/heads/iş", "refs/heads/main"], Read(banded, sideBand: true, step)!.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_missing_or_damaged_report_is_not_an_empty_one()
    {
        Assert.Null(Read("", sideBand: true));
        Assert.Null(Read("0000", sideBand: true));
        Assert.Null(Read("0000", sideBand: false));
        Assert.Null(Read(Plain[..^4], sideBand: false));
        Assert.Null(Read(Plain[..^8], sideBand: false));
        Assert.Null(Read(Packet("\u0001" + Plain[..30]) + "0000", sideBand: true));
        Assert.Null(Read("zzzz", sideBand: false));
        Assert.Null(Read("0002", sideBand: false));
        Assert.Empty(Read(Packet("unpack ok\n") + Packet("ng refs/heads/a x\n") + "0000", sideBand: false)!);
    }
}
