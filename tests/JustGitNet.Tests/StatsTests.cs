using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Pages.Repo;
using JustGitNet.Repos;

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
        Assert.Equal([1, 2], stats.People.Select(p => p.Weeks.Sum()));
        Assert.Equal((1, 1), (stats.People[1].Weeks[^1], stats.People[1].Weeks[^2]));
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

    [Fact]
    public void Lines_are_counted_by_week_without_those_of_others()
    {
        static string Commit(DateTimeOffset at, params string[] files) => $"\0{at.ToUnixTimeSeconds()}\n\n{string.Concat(files.Select(file => file + "\n"))}";
        var stats = LineStats.Parse(
            Commit(Now, "12\t3\ta.cs", "-\t-\tresim.png", "9000\t0\tnode_modules/x/y.js", "1\t0\tx\ty.cs")
            + Commit(Now.AddDays(-5), "0\t7\ta.cs", "99999999999999999999\t1\ta.cs", "-5\t1\ta.cs")
            + Commit(Now.AddDays(-400), "500\t500\teski.cs") + Commit(Now.AddYears(50), "500\t500\tileri.cs") + "\0bozuk\n5\t5\ta.cs\n", Now);

        Assert.Equal(CommitStats.WeekCount, stats.Weeks.Count);
        Assert.Equal((new DateOnly(2026, 12, 21), 13, 3), stats.Weeks[^1]);
        Assert.Equal((new DateOnly(2026, 12, 14), 0, 7), stats.Weeks[^2]);
        Assert.Equal((13, 10, 13), (stats.Added, stats.Removed, stats.Scale));
        Assert.Equal(0, LineStats.Parse("", Now).Scale);
    }

    [Theory]
    [InlineData(new[] { 100_000, 90, 80, 70 }, 160)]
    [InlineData(new[] { 100_000, 50_000, 80, 70 }, 160)]
    [InlineData(new[] { 300, 90, 80, 70 }, 300)]
    [InlineData(new[] { 100_000, 90 }, 100_000)]
    public void One_huge_week_does_not_hide_the_others(int[] weeks, int scale) =>
        Assert.Equal(scale, new LineStats([.. weeks.Select(added => (default(DateOnly), (long)added, 0L))]).Scale);

    [Fact]
    public async Task Merges_are_counted_by_month_for_one_branch()
    {
        var user = await app.AddUserAsync("birlestiren");
        var repo = await app.AddRepoAsync(user, "proje");
        await app.WithServiceAsync((AppDbContext db) =>
        {
            void Add(string target, PullState state, DateTimeOffset? ended, double days) => db.Add(new PullRequest
            {
                RepositoryId = repo.Id, Number = db.PullRequests.Local.Count + 1, Title = "x", Description = "", Source = $"s{db.PullRequests.Local.Count}", Target = target, AuthorId = user.Id,
                State = state, EndedAt = ended, CreatedAt = (ended ?? Now).AddDays(-days),
            });
            Add("main", PullState.Merged, Now, 1);
            Add("main", PullState.Merged, Now.AddDays(-20), 3);
            Add("main", PullState.Merged, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), 100);
            Add("main", PullState.Merged, new DateTimeOffset(2025, 12, 31, 23, 0, 0, TimeSpan.Zero), 1);
            Add("main", PullState.Closed, Now, 50);
            Add("main", PullState.Open, null, 50);
            Add("dev", PullState.Merged, Now, 50);
            return db.SaveChangesAsync();
        });

        var stats = await app.WithServiceAsync((PullService pulls) => pulls.CountMergedAsync(repo.Id, "main", Now));

        Assert.Equal(PullStats.MonthCount, stats.Months.Count);
        Assert.Equal(((new DateOnly(2026, 1, 1), 1), (new DateOnly(2026, 12, 1), 2)), (stats.Months[0], stats.Months[^1]));
        Assert.Equal((3, TimeSpan.FromDays(3), 1), (stats.Months.Sum(m => m.Merged), stats.Median, stats.Open));
        stats = await app.WithServiceAsync((PullService pulls) => pulls.CountMergedAsync(repo.Id, "yok", Now));
        Assert.Equal((0, null, 0), (stats.Months.Sum(m => m.Merged), stats.Median, stats.Open));
    }

    [Theory]
    [InlineData(0.5, "1 dakikadan az")]
    [InlineData(59, "59 dakika")]
    [InlineData(47 * 60, "47 saat")]
    [InlineData(49 * 60, "2 gün")]
    public void Duration(double minutes, string expected) => Assert.Equal(expected, StatsModel.Duration(TimeSpan.FromMinutes(minutes)));

    [Fact]
    public void Numbers_and_bars_are_written_for_the_page()
    {
        Assert.Equal(("0", "999", "1.234.567"), (StatsModel.Count(0), StatsModel.Count(999), StatsModel.Count(1_234_567)));
        Assert.Equal("M1 0h.8v-3h-.8zM2 0h.8v-1h-.8z", StatsModel.Bars([0, 3, 1]));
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

        // The JSON file counts here, what is in node_modules does not.
        Assert.Contains("Eklenen <strong>3</strong>", html);
        Assert.Contains("Silinen <strong>0</strong>", html);
        Assert.Matches("haftası: 3 eklendi, 0 silindi", System.Net.WebUtility.HtmlDecode(html));
        Assert.Contains("Son bir yılda 1 commit", System.Net.WebUtility.HtmlDecode(html));
        Assert.DoesNotContain("Pull request&#x27;ler</h2>", html);
    }
}
