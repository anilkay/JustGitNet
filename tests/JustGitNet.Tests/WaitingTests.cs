using System.Net;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Tests;

public sealed class WaitingTests(AppFixture app) : IClassFixture<AppFixture>
{
    private sealed record Setup(User Owner, User Writer, Repository Repo, GitClient Git, string Work, WebClient Web, WebClient WriterWeb) : IDisposable
    {
        public string Page => $"/{Owner.Username}/proje/pulls/1";

        public void Dispose()
        {
            Git.Dispose();
            Web.Dispose();
            WriterWeb.Dispose();
        }
    }

    /// <summary>The owner's pull request #1 from "yeni" into main. Another user may write to the repository.</summary>
    private async Task<Setup> PrepareAsync(string name)
    {
        var owner = await app.AddUserAsync(name);
        var writer = await app.AddUserAsync(name + "yazan");
        var repo = await app.AddRepoAsync(owner, "proje");
        var git = new GitClient(app.BaseAddress, name, app.TokenOf(name));
        var work = await git.CloneAsync(name, "proje");
        await git.CommitAsync(work, "a.txt", "1\n2\n3\n", "ilk");
        await git.DoAsync(work, "push", "-q", "origin", "main");
        await git.DoAsync(work, "switch", "-q", "-c", "yeni");
        await git.CommitAsync(work, "a.txt", "1\n2\nüç\n", "üç yaz");
        await git.DoAsync(work, "push", "-q", "origin", "yeni");
        var web = await WebClient.LoggedInAsync(app, name);
        await web.PostAsync($"/{name}/proje/settings", "SetAccess", ("username", writer.Username), ("level", "Write"));
        await web.PostAsync($"/{name}/proje/pulls/new?branch=yeni&into=main", "", ("title", "Üç yazıyla"), ("description", ""));
        return new Setup(owner, writer, repo, git, work, web, await WebClient.LoggedInAsync(app, writer.Username));
    }

    private async Task<WaitingPull?> AskAsync(User user, Repository repo) =>
        (await app.WithServiceAsync((WaitingService waiting) => waiting.ListAsync(user, [repo.Id]))).SingleOrDefault();

    private static async Task SayAsync(Setup s, WebClient web, string kind, string text) =>
        await web.PostAsync(s.Page, "Say", ("kind", kind), ("text", text), ("head", await s.Git.DoAsync(s.Work, "rev-parse", "yeni")));

    [Fact]
    public async Task A_review_goes_back_and_forth()
    {
        using var s = await PrepareAsync("bekinceleme");
        Assert.Null(await AskAsync(s.Owner, s.Repo));
        Assert.Equal(ReviewCall.First, (await AskAsync(s.Writer, s.Repo))!.Review);
        Assert.Contains("incelenmedi", await s.WriterWeb.GetTextAsync("/"));

        // Looking at it is not enough.
        await s.WriterWeb.GetTextAsync(s.Page);
        Assert.Equal(ReviewCall.First, (await AskAsync(s.Writer, s.Repo))!.Review);

        await SayAsync(s, s.WriterWeb, "ChangesRequested", "Dört de olsun");
        Assert.Null(await AskAsync(s.Writer, s.Repo));
        Assert.True(await AskAsync(s.Owner, s.Repo) is { HasObjection: true, IsApproved: false, News: 1 });
        Assert.Contains("değişiklik istendi", await s.Web.GetTextAsync("/"));

        await s.Git.CommitAsync(s.Work, "a.txt", "1\n2\nüç\ndört\n", "dört");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "yeni");
        Assert.Equal(ReviewCall.Again, (await AskAsync(s.Writer, s.Repo))!.Review);
        Assert.Contains("yeni hâline bakın", await s.WriterWeb.GetTextAsync("/"));
        await s.Web.GetTextAsync(s.Page);
        Assert.Null(await AskAsync(s.Owner, s.Repo));

        await SayAsync(s, s.WriterWeb, "Approved", "");
        Assert.Null(await AskAsync(s.Writer, s.Repo));
        Assert.True((await AskAsync(s.Owner, s.Repo))!.IsApproved);

        await s.Web.PostAsync(s.Page, "Merge", ("head", (await s.Git.DoAsync(s.Work, "rev-parse", "yeni"))), ("way", "merge"));
        Assert.Null(await AskAsync(s.Owner, s.Repo));
        Assert.DoesNotContain("Sizi bekleyenler <", await s.Web.GetTextAsync("/"));
    }

    [Fact]
    public async Task Words_are_news_until_they_are_seen()
    {
        using var s = await PrepareAsync("bekyanit");
        await SayAsync(s, s.WriterWeb, "Comment", "Neden?");
        await SayAsync(s, s.WriterWeb, "Comment", "Bir de şu");
        Assert.Equal(2, (await AskAsync(s.Owner, s.Repo))!.News);
        Assert.Contains("2 yeni yorum", await s.Web.GetTextAsync("/"));

        await s.Web.GetTextAsync(s.Page);
        Assert.Null(await AskAsync(s.Owner, s.Repo));
        await SayAsync(s, s.Web, "Comment", "Çünkü");
        Assert.Equal(1, (await AskAsync(s.Writer, s.Repo))!.News);

        // Whoever answers without opening the page again has seen what is there, as far as that goes.
        await SayAsync(s, s.WriterWeb, "Comment", "Anladım");
        Assert.Equal(0, (await AskAsync(s.Writer, s.Repo))!.News);
    }

    [Fact]
    public async Task Who_has_nothing_to_do_with_it_is_left_alone()
    {
        using var s = await PrepareAsync("bekbaska");
        var reader = await app.AddUserAsync("bekokur");
        var admin = await app.AddUserAsync("bekyonetici", admin: true);
        await s.Web.PostAsync($"/{s.Owner.Username}/proje/settings", "SetAccess", ("username", "bekokur"), ("level", "Read"));
        await SayAsync(s, s.WriterWeb, "Comment", "Bir söz");
        Assert.Null(await AskAsync(reader, s.Repo));
        Assert.Null(await AskAsync(admin, s.Repo));
    }

    [Fact]
    public async Task What_an_agent_did_waits_for_its_user()
    {
        using var s = await PrepareAsync("bekagent");
        await app.WithServiceAsync(async (AppDbContext db) =>
        {
            var pull = await db.PullRequests.SingleAsync(p => p.RepositoryId == s.Repo.Id);
            pull.Agent = "claude-code";
            db.Add(new PullEvent
            {
                PullRequestId = pull.Id, UserId = s.Owner.Id, Agent = "claude-code", Kind = PullEventKind.Comment, Text = "Şöyle olsun", At = DateTimeOffset.UtcNow,
                Path = "a.txt", Line = 3, CommitId = new string('a', 40), Fix = "3\n", FixLines = 1, FixStart = 3,
            });
            return await db.SaveChangesAsync();
        });
        Assert.True(await AskAsync(s.Owner, s.Repo) is { IsNewWork: true, Fixes: 1, News: 1 });
        await s.Web.GetTextAsync(s.Page);
        Assert.True(await AskAsync(s.Owner, s.Repo) is { IsNewWork: false, Fixes: 1, News: 0 });

        var id = await app.WithServiceAsync((AppDbContext db) => db.PullEvents.Where(e => e.Fix != null && e.UserId == s.Owner.Id).Select(e => e.Id).SingleAsync());
        await s.Web.PostAsync(s.Page, "Done", ("id", $"{id}"), ("value", "true"));
        Assert.Null(await AskAsync(s.Owner, s.Repo));
    }

    [Fact]
    public async Task Who_is_asked_to_review_it_is_told_and_the_others_are_not()
    {
        using var s = await PrepareAsync("beksecim");
        var reader = await app.AddUserAsync("beksecilen");
        await app.AddUserAsync("bekyabanci");
        await s.Web.PostAsync($"/{s.Owner.Username}/proje/settings", "SetAccess", ("username", reader.Username), ("level", "Read"));
        var page = await s.Web.GetTextAsync(s.Page);
        Assert.Contains("value=\"beksecilen\"", page);
        Assert.DoesNotContain("value=\"beksecim\"", page);
        Assert.DoesNotContain("bekyabanci", page);

        // Of those who may not read it nothing comes, nor of the author.
        await s.Web.PostAsync(s.Page, "Ask", ("reviewer", "beksecilen"), ("reviewer", "bekyabanci"), ("reviewer", "beksecim"));
        Assert.Contains("incelemesi bekleniyor", await s.Web.GetTextAsync(s.Page));
        Assert.Equal(1, await app.WithServiceAsync((AppDbContext db) => db.PullCalls.CountAsync(c => c.IsReviewer && db.PullRequests.Any(p => p.Id == c.PullRequestId && p.RepositoryId == s.Repo.Id))));
        Assert.Equal(ReviewCall.Asked, (await AskAsync(reader, s.Repo))!.Review);
        Assert.Null(await AskAsync(s.Writer, s.Repo));

        using (var web = await WebClient.LoggedInAsync(app, reader.Username))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await web.PostAsync(s.Page, "Ask", ("reviewer", "beksecilen"))).StatusCode);
            await SayAsync(s, web, "Approved", "");
        }

        Assert.Null(await AskAsync(reader, s.Repo));
        Assert.DoesNotContain("incelemesi bekleniyor", await s.Web.GetTextAsync(s.Page));
        await s.Web.PostAsync(s.Page, "Ask");
        Assert.False(await app.WithServiceAsync((AppDbContext db) => db.PullCalls.AnyAsync(c => c.UserId == reader.Id && c.IsReviewer)));
    }

    [Fact]
    public async Task A_name_after_an_at_sign_calls_somebody()
    {
        using var s = await PrepareAsync("bekcagri");
        var reader = await app.AddUserAsync("bekcagrilan");
        await s.Web.PostAsync($"/{s.Owner.Username}/proje/settings", "SetAccess", ("username", reader.Username), ("level", "Read"));
        await SayAsync(s, s.Web, "Comment", "`@bekcagrilan` ve a@bekcagrilan ve @bekcagrilanlar değil");
        Assert.Null(await AskAsync(reader, s.Repo));
        await SayAsync(s, s.Web, "Comment", "Bakar mısın @bekcagrilan? @bekcagri de burada, @yokboyle yok.");
        Assert.True(await AskAsync(reader, s.Repo) is { IsNamed: true, Review: ReviewCall.None });
        Assert.Null(await AskAsync(s.Owner, s.Repo));

        using var web = await WebClient.LoggedInAsync(app, reader.Username);
        Assert.Contains("sizi çağırdı", await web.GetTextAsync("/"));
        var page = await web.GetTextAsync(s.Page);
        Assert.Contains("mısın <strong class=\"user\">@bekcagrilan</strong>?", page);
        Assert.DoesNotContain(">@yokboyle<", page);
        Assert.Null(await AskAsync(reader, s.Repo));

        // Even if the comment is gone, looking at the pull request is enough.
        await SayAsync(s, s.Web, "Comment", "@bekcagrilan yine");
        var id = await app.WithServiceAsync((AppDbContext db) => db.PullEvents.Where(e => e.UserId == s.Owner.Id).MaxAsync(e => e.Id));
        await s.Web.PostAsync(s.Page, "DeleteComment", ("id", $"{id}"));
        await web.GetTextAsync(s.Page);
        Assert.Null(await AskAsync(reader, s.Repo));
    }

    [Fact]
    public async Task A_new_pull_request_can_ask_and_call()
    {
        using var s = await PrepareAsync("bekyeni");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "yeni:refs/heads/ikinci");
        await s.WriterWeb.PostAsync("/bekyeni/proje/pulls/new?branch=ikinci&into=main", "", ("title", "İkinci"), ("description", "@bekyeni bak"), ("reviewer", "bekyeni"));
        var waiting = (await app.WithServiceAsync((WaitingService service) => service.ListAsync(s.Owner, [s.Repo.Id]))).Single(item => item.Pull.Number == 2);
        Assert.True(waiting is { Review: ReviewCall.Asked, IsNamed: true });
        await s.Web.GetTextAsync("/bekyeni/proje/pulls/2");
        waiting = (await app.WithServiceAsync((WaitingService service) => service.ListAsync(s.Owner, [s.Repo.Id]))).Single(item => item.Pull.Number == 2);
        Assert.True(waiting is { Review: ReviewCall.Asked, IsNamed: false });
    }
}
