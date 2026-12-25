using System.Net;
using JustGitNet.Data;

namespace JustGitNet.Tests;

public sealed class PullSinceTests(AppFixture app) : IClassFixture<AppFixture>
{
    private const string Text = "bir\niki\nüç\ndört\nbeş\naltı\nyedi\nsekiz\ndokuz\non\n";

    private sealed record Setup(Repository Repo, GitClient Git, string Work, WebClient Author, WebClient Reader, string Page) : IDisposable
    {
        public void Dispose()
        {
            Git.Dispose();
            Author.Dispose();
            Reader.Dispose();
        }

        public Task<string> TipAsync() => Git.DoAsync(Work, "rev-parse", "HEAD");

        public async Task CommitAsync(string file, string content, string message)
        {
            await Git.CommitAsync(Work, file, content, message);
            await Git.DoAsync(Work, "push", "-q", "--force", "origin", "HEAD");
        }

        public async Task<string> ReadAsync(string address = "", WebClient? who = null)
        {
            var response = await (who ?? Reader).GetAsync(Page + address);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        }

        /// <summary>Returns the commit that is approved.</summary>
        public async Task<string> ApproveAsync()
        {
            var tip = await TipAsync();
            Assert.Equal(HttpStatusCode.Redirect, (await Reader.PostAsync(Page, "Say", ("kind", "Approved"), ("head", tip))).StatusCode);
            return tip;
        }
    }

    /// <summary>A pull request of "NAME" from yeni to main, with a file "a.txt" of its own, and "NAMEokur" who looks at it.</summary>
    private async Task<Setup> PrepareAsync(string name)
    {
        var user = await app.AddUserAsync(name);
        var repo = await app.AddRepoAsync(user, "proje");
        await app.GrantAsync(repo, await app.AddUserAsync(name + "okur"), AccessLevel.Read);
        var git = new GitClient(app.BaseAddress, name, app.TokenOf(name));
        var work = await git.CloneAsync(name, "proje");
        await git.CommitAsync(work, "ortak.txt", Text, "ilk");
        await git.DoAsync(work, "push", "-q", "origin", "main");
        await git.DoAsync(work, "switch", "-q", "-c", "yeni");
        var s = new Setup(repo, git, work, await WebClient.LoggedInAsync(app, name), await WebClient.LoggedInAsync(app, name + "okur"), $"/{name}/proje/pulls/1");
        await s.CommitAsync("a.txt", "eski satır\n", "a'yı ekle");
        Assert.Equal(HttpStatusCode.Redirect, (await s.Author.PostAsync($"/{name}/proje/pulls/new?branch=yeni&into=main", "", ("title", "Deneme"))).StatusCode);
        return s;
    }

    [Fact]
    public async Task Shows_only_what_came_after_the_last_look()
    {
        using var s = await PrepareAsync("sonra");
        Assert.DoesNotContain("Son bakışınızdan beri", await s.ReadAsync());
        var seen = await s.ApproveAsync();
        Assert.DoesNotContain("Son bakışınızdan beri", await s.ReadAsync());

        await s.CommitAsync("b.txt", "yeni satır\n", "b'yi ekle");
        var page = await s.ReadAsync();
        Assert.Contains("Son bakışınızdan beri 1 yeni commit var.", page);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "<span class=\"tag accent\">yeni</span>"));
        Assert.Contains($"{s.Page}/since/{seen}", page);

        var since = await s.ReadAsync($"/since/{seen}");
        Assert.Contains("Son bakışınızdan beri ne değişti?", since);
        Assert.Contains("1 yeni commit", since);
        Assert.Contains("yeni satır", since);
        Assert.DoesNotContain("eski satır", since);

        // The author sees how old the approval is, but is not told about their own commits.
        var own = await s.ReadAsync(who: s.Author);
        Assert.DoesNotContain("Son bakışınızdan beri", own);
        Assert.Contains($"href=\"{s.Page}/since/{seen}\"", own);
        Assert.Contains("sonraokur baktığından beri ne değişti?", await s.ReadAsync($"/since/{seen}", s.Author));
    }

    [Fact]
    public async Task Leaves_out_what_came_from_the_target()
    {
        using var s = await PrepareAsync("sonrahedef");
        var seen = await s.ApproveAsync();
        await s.Git.DoAsync(s.Work, "switch", "-q", "main");
        await s.CommitAsync("ortak.txt", Text.Replace("on\n", "main'in satırı\n"), "main ilerledi");
        await s.Git.DoAsync(s.Work, "switch", "-q", "yeni");

        // Merged: another tip, but nothing new to look at.
        await s.Git.DoAsync(s.Work, "merge", "-q", "--no-edit", "main");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "HEAD");
        Assert.Contains("Branch son bakışınızdan beri değişti.", await s.ReadAsync());
        var since = await s.ReadAsync($"/since/{seen}");
        Assert.Contains("Merge'in sonucu aynı", since);
        Assert.DoesNotContain("main'in satırı", since);

        // Rebased, with one more commit: the old one has another id now, and still is not new.
        await s.Git.DoAsync(s.Work, "reset", "-q", "--hard", seen);
        await s.Git.DoAsync(s.Work, "rebase", "-q", "main");
        await s.CommitAsync("b.txt", "yeni satır\n", "b'yi ekle");
        Assert.Contains("Son bakışınızdan beri 1 yeni commit var.", await s.ReadAsync());
        since = await s.ReadAsync($"/since/{seen}");
        Assert.Contains("yeni satır", since);
        Assert.DoesNotContain("eski satır", since);
        Assert.DoesNotContain("main'in satırı", since);
    }

    [Fact]
    public async Task Compares_the_branch_itself_if_there_is_a_conflict()
    {
        using var s = await PrepareAsync("sonraconflict");
        var seen = await s.ApproveAsync();
        await s.CommitAsync("ortak.txt", Text.Replace("bir\n", "branch'in satırı\n"), "branch değiştirdi");
        await s.Git.DoAsync(s.Work, "switch", "-q", "main");
        await s.CommitAsync("ortak.txt", Text.Replace("bir\n", "main'in satırı\n"), "main değiştirdi");

        var since = await s.ReadAsync($"/since/{seen}");
        Assert.Contains("Merge'de conflict olduğu için", since);
        Assert.Contains("branch'in satırı", since);
        Assert.DoesNotContain("<<<<<<<", since);
        Assert.DoesNotContain("eski satır", since);
    }

    [Fact]
    public async Task Knows_only_the_commits_somebody_looked_at()
    {
        using var s = await PrepareAsync("sonrabilinen");
        var first = await s.Git.DoAsync(s.Work, "rev-parse", "main");
        var seen = await s.ApproveAsync();
        foreach (var address in new[] { first, new string('0', 40), "main", "--all" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await s.Reader.GetAsync($"{s.Page}/since/{address}")).StatusCode);
        }

        await app.AddUserAsync("sonrayabanci");
        using var stranger = await WebClient.LoggedInAsync(app, "sonrayabanci");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"{s.Page}/since/{seen}")).StatusCode);

        // Once it has ended there is nothing left to look at again.
        await s.Author.PostAsync(s.Page, "Close");
        var ended = await s.Reader.GetAsync($"{s.Page}/since/{seen}");
        Assert.Equal((HttpStatusCode.Redirect, s.Page), (ended.StatusCode, ended.Headers.Location!.ToString()));
    }
}
