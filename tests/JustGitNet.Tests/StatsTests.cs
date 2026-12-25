using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Pages.Repo;

namespace JustGitNet.Tests;

public class StatsTests(AppFixture app) : IClassFixture<AppFixture>
{
    // A Friday.
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    private static string Line(string name, DateTimeOffset at, string moment = "5 09") => $"{name}\0{at.ToUnixTimeSeconds()}\0{moment}\0\n";

    [Fact]
    public void Commits_are_counted_by_person_week_and_hour()
    {
        var stats = CommitStats.Parse(
            Line("Ayşe", Now, "5 15") + Line("Ali", Now.AddDays(-4)) + Line("Ayşe", Now.AddDays(-5), "7 23") + Line("ali", Now.AddDays(-400), "1 00") + "bozuk\n",
            Now, isCut: false);

        Assert.Equal(4, stats.Commits);
        Assert.Equal(["Ali 2", "Ayşe 2"], stats.People.Select(p => $"{p.Name} {p.Commits}"));
        Assert.Equal(Now.AddDays(-400), stats.First);
        Assert.Equal(CommitStats.WeekCount, stats.Weeks.Count);
        Assert.Equal((new DateOnly(2026, 12, 21), 2), stats.Weeks[^1]);
        Assert.Equal((new DateOnly(2026, 12, 14), 1), stats.Weeks[^2]);
        Assert.Equal(3, stats.Weeks.Sum(week => week.Commits));
        Assert.Equal((1, 1, 1, 1), (stats.Hours[4][15], stats.Hours[4][9], stats.Hours[6][23], stats.Hours[0][0]));
    }

    [Fact]
    public void Strange_clocks_do_no_harm()
    {
        var stats = CommitStats.Parse(Line("a", Now.AddYears(50)) + "b\0" + "99999999999999999999\05 09\0\nc\0-5\05 09\0\n" + "d\00\09 99\0\n", Now, isCut: false);

        Assert.Equal((1, DateTimeOffset.UnixEpoch), (stats.Commits, stats.First));
        Assert.Equal(0, stats.Hours.Sum(day => day.Sum()));
        Assert.Equal(0, CommitStats.Parse("", Now, isCut: false).Commits);
    }

    [Theory]
    [InlineData(0.004, "<%1")]
    [InlineData(0.126, "%13")]
    [InlineData(1, "%100")]
    public void Percent(double share, string expected) => Assert.Equal(expected, StatsModel.Percent(share));

    [Fact]
    public async Task Page_shows_people_and_languages_of_the_branch()
    {
        var user = await app.AddUserAsync("sayan");
        await app.AddRepoAsync(user, "proje");
        using var git = new GitClient(app.BaseAddress, "sayan", app.TokenOf("sayan"));
        var work = await git.CloneAsync("sayan", "proje");
        Directory.CreateDirectory(Path.Combine(work, "node_modules"));
        await File.WriteAllTextAsync(Path.Combine(work, "node_modules", "x.php"), new string('x', 9000));
        await File.WriteAllTextAsync(Path.Combine(work, "veri.json"), new string('1', 9000));
        await File.WriteAllTextAsync(Path.Combine(work, "a.py"), new string('x', 250));
        await git.DoAsync(work, "add", ".");
        await git.CommitAsync(work, "b.cs", new string('x', 750), "ilk");
        await git.DoAsync(work, "-c", "user.name=Zeki && Co", "commit", "--quiet", "--allow-empty", "-m", "boş", "--date=2026-01-05T03:30:00+0300");
        await git.DoAsync(work, "push", "--quiet", "origin", "main");
        using var web = await WebClient.LoggedInAsync(app, "sayan");

        var html = await (await web.GetAsync("/sayan/proje/stats")).Content.ReadAsStringAsync();

        Assert.Contains("C# <span class=\"muted\">%75</span>", html.Replace("&#x23;", "#"));
        Assert.Contains("Python <span class=\"muted\">%25</span>", html);
        Assert.DoesNotContain("JSON", html);
        Assert.DoesNotContain("PHP", html);
        Assert.Contains("Zeki &amp;&amp; Co", html);
        Assert.Contains("Pazartesi 03:00, 1 commit", html);
        Assert.DoesNotContain("style=", html);
    }
}
