using System.Net;
using JustGitNet.Data;
using JustGitNet.Learning;

namespace JustGitNet.Tests;

public class JourneyTests(AppFixture app) : IClassFixture<AppFixture>
{
    private static int _count;

    private sealed record Newcomer(User User, Repository Repo, GitClient Git, WebClient Browser) : IDisposable
    {
        public void Dispose()
        {
            Git.Dispose();
            Browser.Dispose();
        }
    }

    /// <summary>Someone who has not done anything yet, with a repository of their own.</summary>
    private async Task<Newcomer> NewcomerAsync()
    {
        var user = await app.AddUserAsync($"yolcu{Interlocked.Increment(ref _count)}");
        var repo = await app.AddRepoAsync(user, "proje");
        return new Newcomer(user, repo, new GitClient(app.BaseAddress, user.Username, app.TokenOf(user.Username)), await WebClient.LoggedInAsync(app, user.Username));
    }

    private async Task<Station[]> ReachedAsync(User user) =>
        [.. (await app.WithServiceAsync((Journey journey) => journey.ListAsync(user.Id))).Select(visit => visit.Station).Order()];

    [Fact]
    public async Task Stations_are_reached_by_really_doing_it()
    {
        using var newcomer = await NewcomerAsync();
        var (user, _, git, browser) = newcomer;
        Assert.Empty(await ReachedAsync(user));

        await browser.PostAsync("/account", "CreateToken", ("name", "dizüstü"), ("repo", ""));
        Assert.Equal([Station.Token], await ReachedAsync(user));

        var work = await git.CloneAsync(user.Username, "proje");
        Assert.Equal([Station.Token, Station.Clone], await ReachedAsync(user));

        await git.CommitAsync(work, "a.txt", "1", "ilk");
        await git.DoAsync(work, "push", "--quiet", "origin", "HEAD:main");
        Assert.Equal([Station.Token, Station.Clone, Station.Push], await ReachedAsync(user));

        await git.DoAsync(work, "switch", "--quiet", "-c", "dev");
        await git.CommitAsync(work, "b.txt", "1", "dev");
        await git.DoAsync(work, "push", "--quiet", "origin", "dev");
        Assert.Equal([Station.Token, Station.Clone, Station.Push, Station.Branch], await ReachedAsync(user));

        var id = await git.DoAsync(work, "rev-parse", "HEAD");
        await browser.GetTextAsync($"/{user.Username}/proje/commit/{id}");
        await browser.GetTextAsync($"/{user.Username}/proje/merge-preview?branch=dev");
        Assert.Equal([Station.Token, Station.Clone, Station.Push, Station.Branch, Station.Commit, Station.Preview], await ReachedAsync(user));

        await git.DoAsync(work, "switch", "--quiet", "--detach", "origin/main");
        await git.DoAsync(work, "merge", "--quiet", "--no-ff", "-m", "birleştir", "dev");
        await git.DoAsync(work, "push", "--quiet", "origin", "HEAD:main");
        Assert.DoesNotContain(Station.Tag, await ReachedAsync(user));
        Assert.Contains(Station.Merge, await ReachedAsync(user));

        await git.DoAsync(work, "tag", "v1");
        await git.DoAsync(work, "push", "--quiet", "origin", "v1");
        Assert.Equal(Enum.GetValues<Station>(), await ReachedAsync(user));
        Assert.Contains("Hat şefi", await browser.GetTextAsync("/journey"));
    }

    [Fact]
    public async Task Refused_pushes_do_not_count()
    {
        using var newcomer = await NewcomerAsync();
        var (owner, repo, git, browser) = newcomer;
        await app.AddRuleAsync(repo, "*");
        var writer = await app.AddUserAsync($"yazar{Interlocked.Increment(ref _count)}");
        await app.GrantAsync(repo, writer, AccessLevel.Write);
        using var other = new GitClient(app.BaseAddress, writer.Username, app.TokenOf(writer.Username));

        var work = await other.CloneAsync(owner.Username, "proje");
        await other.CommitAsync(work, "a.txt", "1", "ilk");
        Assert.NotEqual(0, (await other.RunAsync(work, "push", "origin", "HEAD:main")).ExitCode);
        Assert.Equal([Station.Clone], await ReachedAsync(writer));
        Assert.Empty(await ReachedAsync(owner)); // Everyone has a line of their own.
    }

    [Fact]
    public async Task First_push_with_old_merges_is_not_a_merge()
    {
        using var newcomer = await NewcomerAsync();
        var (user, _, git, browser) = newcomer;
        var work = await git.CloneAsync(user.Username, "proje");
        await git.CommitAsync(work, "a.txt", "1", "ilk");
        await git.DoAsync(work, "branch", "-M", "main");
        await git.DoAsync(work, "switch", "--quiet", "-c", "yan");
        await git.CommitAsync(work, "b.txt", "1", "yan");
        await git.DoAsync(work, "switch", "--quiet", "main");
        await git.DoAsync(work, "merge", "--quiet", "--no-ff", "-m", "birleştir", "yan");
        await git.DoAsync(work, "push", "--quiet", "origin", "main");
        Assert.Equal([Station.Clone, Station.Push], await ReachedAsync(user));
    }

    [Fact]
    public async Task New_station_is_announced_once()
    {
        using var newcomer = await NewcomerAsync();
        var (user, _, git, browser) = newcomer;
        Assert.DoesNotContain("Yeni durak", await browser.GetTextAsync("/"));
        await git.CloneAsync(user.Username, "proje");
        var html = await browser.GetTextAsync("/");
        Assert.Contains("Yeni durak", html);
        Assert.Contains("train at-2", html);
        Assert.DoesNotContain("style=", html); // The page's own security policy would ignore it.
        Assert.DoesNotContain("Yeni durak", await browser.GetTextAsync("/"));
    }

    [Fact]
    public async Task Reaching_a_station_again_or_at_the_same_time_changes_nothing()
    {
        using var newcomer = await NewcomerAsync();
        var (user, _, git, browser) = newcomer;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            app.WithServiceAsync(async (Journey journey) => { await journey.ReachAsync(user, Station.Push); return 0; })));
        Assert.Equal([Station.Push], await ReachedAsync(user));
    }

    [Fact]
    public async Task Last_station_is_celebrated()
    {
        using var newcomer = await NewcomerAsync();
        foreach (var station in Enum.GetValues<Station>().SkipLast(1))
        {
            await app.WithServiceAsync(async (Journey journey) => { await journey.ReachAsync(newcomer.User, station); return 0; });
        }

        Assert.DoesNotContain("confetti", await newcomer.Browser.GetTextAsync("/"));
        await app.WithServiceAsync(async (Journey journey) => { await journey.ReachAsync(newcomer.User, Station.Tag); return 0; });
        Assert.Contains("confetti", await newcomer.Browser.GetTextAsync("/"));
        Assert.DoesNotContain("confetti", await newcomer.Browser.GetTextAsync("/"));
    }

    [Fact]
    public async Task Each_user_can_turn_it_off_and_on_again()
    {
        using var newcomer = await NewcomerAsync();
        using var other = await NewcomerAsync();
        var (user, _, git, browser) = newcomer;
        var work = await git.CloneAsync(user.Username, "proje");

        Assert.Equal(HttpStatusCode.Redirect, (await browser.PostAsync("/account", "SetJourney", ("on", "false"))).StatusCode);
        var home = await browser.GetTextAsync("/");
        Assert.DoesNotContain("/journey", home); // Not even the station from before.
        Assert.DoesNotContain("Yeni durak", home);
        Assert.Contains("kapalı", await browser.GetTextAsync("/journey"));
        await git.CommitAsync(work, "a.txt", "1", "ilk");
        await git.DoAsync(work, "push", "--quiet", "origin", "HEAD:main");
        Assert.Equal([Station.Clone], await ReachedAsync(user));
        Assert.Contains("href=\"/journey\"", await other.Browser.GetTextAsync("/"));

        await browser.PostAsync("/account", "SetJourney", ("on", "true"));
        Assert.Contains("1/8", await browser.GetTextAsync("/"));
        await git.DoAsync(work, "push", "--quiet", "origin", "HEAD:dev");
        Assert.Contains(Station.Push, await ReachedAsync(user));
    }

    [Theory]
    [InlineData("")]
    [InlineData("belki")]
    public async Task Unreadable_choice_changes_nothing(string on)
    {
        using var newcomer = await NewcomerAsync();
        await newcomer.Browser.PostAsync("/account", "SetJourney", ("on", on));
        Assert.Contains("href=\"/journey\"", await newcomer.Browser.GetTextAsync("/"));
    }

    [Fact]
    public async Task Home_page_shows_the_next_station()
    {
        using var newcomer = await NewcomerAsync();
        var (_, _, git, browser) = newcomer;
        var html = await browser.GetTextAsync("/");
        Assert.Contains("0/8", html);
        Assert.Contains("href=\"/journey\"", html);
        Assert.Contains("Yolcu", await browser.GetTextAsync("/journey"));
    }

    [Fact]
    public async Task Every_page_has_a_lesson_and_the_button_for_it()
    {
        var admin = await app.AddUserAsync("ogretmen", admin: true);
        await app.AddRepoAsync(admin, "ders");
        await app.AddRepoAsync(admin, "bos");
        using var git = new GitClient(app.BaseAddress, "ogretmen", app.TokenOf("ogretmen"));
        var work = await git.CloneAsync("ogretmen", "ders");
        await git.CommitAsync(work, "a.txt", "1", "ilk");
        await git.DoAsync(work, "push", "--quiet", "origin", "HEAD:main", "HEAD:dev");
        var id = await git.DoAsync(work, "rev-parse", "HEAD");
        using var browser = await WebClient.LoggedInAsync(app, "ogretmen");
        foreach (var page in new[]
                 {
                     "/", "/repos/new", "/account", "/admin/users", "/admin/storage", "/admin/log", "/ogretmen/bos", "/ogretmen/ders", "/ogretmen/ders/branches",
                     $"/ogretmen/ders/commit/{id}", "/ogretmen/ders/merge-preview", "/ogretmen/ders/pulls", "/ogretmen/ders/pulls/new", "/ogretmen/ders/cherry",
                     $"/ogretmen/ders/cherry-pick/{id}", "/ogretmen/ders/settings",
                     "/ogretmen/bos/files", "/ogretmen/bos/stats", "/ogretmen/ders/stats", "/ogretmen/ders/files", "/ogretmen/ders/files/a.txt", $"/ogretmen/ders/files/a.txt?commit={id}",
                 })
        {
            var html = await browser.GetTextAsync(page);
            Assert.True(html.Split("class=\"lesson\"").Length == 2, page);
            Assert.Contains("data-teach-toggle", html);
            Assert.DoesNotContain("style=", html);
        }

        using var visitor = new WebClient(app.BaseAddress);
        Assert.Equal(HttpStatusCode.Redirect, (await visitor.GetAsync("/journey")).StatusCode);
    }
}
