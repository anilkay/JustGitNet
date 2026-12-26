using System.Net;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Tests;

public sealed class PullDemandTests(AppFixture app) : IClassFixture<AppFixture>
{
    private sealed record Setup(string Name, Repository Repo, GitClient Git, string Work, WebClient Owner) : IDisposable
    {
        public string Page => $"/{Name}/proje/pulls/1";

        public void Dispose()
        {
            Git.Dispose();
            Owner.Dispose();
        }

        public Task<string> TipAsync() => Git.DoAsync(Work, "rev-parse", "HEAD");

        public async Task<string> ReadAsync(string? page = null) =>
            WebUtility.HtmlDecode(await (await Owner.GetAsync(page ?? Page)).Content.ReadAsStringAsync());

        public async Task SayAsync(WebClient who, string kind) =>
            Assert.Equal(HttpStatusCode.Redirect, (await who.PostAsync(Page, "Say", ("kind", kind), ("head", await TipAsync()), ("text", "söz"))).StatusCode);

        public async Task<HttpResponseMessage> MergeAsync() => await Owner.PostAsync(Page, "Merge", ("head", await TipAsync()), ("way", "merge"));
    }

    private async Task<Setup> PrepareAsync(string name, string approvals)
    {
        var user = await app.AddUserAsync(name);
        var repo = await app.AddRepoAsync(user, "proje");
        await app.AddRuleAsync(repo, "main");
        var git = new GitClient(app.BaseAddress, name, app.TokenOf(name));
        var work = await git.CloneAsync(name, "proje");
        var owner = await WebClient.LoggedInAsync(app, name);
        var rule = await app.WithServiceAsync((AppDbContext db) => db.BranchRules.Where(r => r.RepositoryId == repo.Id).Select(r => r.Id).SingleAsync());
        var saved = await owner.PostAsync($"/{name}/proje/settings", "SetRuleApprovals", ("ruleId", $"{rule}"), ("approvals", approvals));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);

        // The branch has to come from somewhere, so the first push of it is allowed.
        await git.CommitAsync(work, "a.txt", "1\n", "ilk");
        await git.DoAsync(work, "push", "-q", "origin", "main");
        await git.DoAsync(work, "switch", "-q", "-c", "yeni");
        await git.CommitAsync(work, "b.txt", "2\n", "ikinci");
        await git.DoAsync(work, "push", "-q", "origin", "yeni");
        Assert.Equal(HttpStatusCode.Redirect, (await owner.PostAsync($"/{name}/proje/pulls/new?branch=yeni&into=main", "", ("title", "Deneme"))).StatusCode);
        return new Setup(name, repo, git, work, owner);
    }

    private async Task<WebClient> JoinAsync(Setup s, string name, AccessLevel level)
    {
        await app.GrantAsync(s.Repo, await app.AddUserAsync(name), level);
        return await WebClient.LoggedInAsync(app, name);
    }

    [Fact]
    public async Task Nobody_pushes_to_a_branch_that_takes_pull_requests_only()
    {
        using var s = await PrepareAsync("yalnizpr", "0");
        foreach (var target in new[] { "yeni:main", "+yeni:main", ":main" })
        {
            var push = await s.Git.RunAsync(s.Work, "push", "origin", target);
            Assert.NotEqual(0, push.ExitCode);
            Assert.Contains("yalnızca PR ile değişir", push.Error);
        }

        Assert.Contains("yalnızca PR ile</span>", await s.ReadAsync("/yalnizpr/proje/settings"));
        Assert.Equal(HttpStatusCode.Redirect, (await s.MergeAsync()).StatusCode);
        Assert.Contains("Merge edildi", await s.ReadAsync());

        var audit = await app.WithServiceAsync((AppDbContext db) => db.AuditEntries.Where(e => e.RepoName == "yalnizpr/proje").Select(e => e.Text).ToListAsync());
        Assert.Contains("main kuralında PR'ı zorunlu yaptı", audit);
    }

    [Fact]
    public async Task Waits_for_the_approvals_that_count()
    {
        using var s = await PrepareAsync("onayli", "1");
        using var writer = await JoinAsync(s, "onayliyazar", AccessLevel.Write);
        using var reader = await JoinAsync(s, "onayliokur", AccessLevel.Read);

        async Task AssertWaitsAsync(string why)
        {
            var refused = await s.MergeAsync();
            Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
            Assert.Contains(why, WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()));
            var page = await s.ReadAsync();
            Assert.Contains(why, page);
            Assert.DoesNotContain("handler=Merge", page);
        }

        await AssertWaitsAsync("Merge için 1 onay gerekiyor, henüz yok.");
        await s.SayAsync(reader, "Approved");
        await AssertWaitsAsync("henüz yok");

        // An approval is for what was there.
        await s.SayAsync(writer, "Approved");
        Assert.Contains("Gereken 1 onay var.", await s.ReadAsync());
        await s.Git.CommitAsync(s.Work, "b.txt", "3\n", "üçüncü");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "yeni");
        await AssertWaitsAsync("henüz yok");

        await s.SayAsync(writer, "ChangesRequested");
        await AssertWaitsAsync("onayliyazar değişiklik istedi.");
        await s.SayAsync(writer, "Approved");
        Assert.Equal(HttpStatusCode.Redirect, (await s.MergeAsync()).StatusCode);
        Assert.Contains("Merge edildi", await s.ReadAsync());
    }

    [Fact]
    public async Task Does_not_count_the_approval_of_who_pushed_the_last_commit()
    {
        using var s = await PrepareAsync("kendionayi", "1");
        using var writer = await JoinAsync(s, "kendionayiyazar", AccessLevel.Write);
        using var git = new GitClient(app.BaseAddress, "kendionayiyazar", app.TokenOf("kendionayiyazar"));
        var work = await git.CloneAsync("kendionayi", "proje");
        await git.DoAsync(work, "switch", "-q", "yeni");
        await git.CommitAsync(work, "c.txt", "gizlice\n", "bir şey daha");
        await git.DoAsync(work, "push", "-q", "origin", "yeni");
        await s.Git.DoAsync(s.Work, "pull", "-q", "origin", "yeni");

        await s.SayAsync(writer, "Approved");
        Assert.Equal(HttpStatusCode.OK, (await s.MergeAsync()).StatusCode);
        Assert.Contains("Merge için 1 onay gerekiyor, henüz yok.", await s.ReadAsync());
    }

    [Fact]
    public async Task The_list_counts_approvals_of_the_last_commit_only()
    {
        using var s = await PrepareAsync("listeonayi", "1");
        using var writer = await JoinAsync(s, "listeonayiyazar", AccessLevel.Write);
        await s.SayAsync(writer, "Approved");
        Assert.Contains("1 onay", await s.ReadAsync("/listeonayi/proje/pulls"));
        await s.Git.CommitAsync(s.Work, "b.txt", "3\n", "üçüncü");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "yeni");
        Assert.DoesNotContain("1 onay", await s.ReadAsync("/listeonayi/proje/pulls"));
        Assert.DoesNotContain("1 onay", await s.ReadAsync("/"));

        // What was merged keeps those it was merged with.
        await s.SayAsync(writer, "Approved");
        Assert.Equal(HttpStatusCode.Redirect, (await s.MergeAsync()).StatusCode);
        Assert.Contains("1 onay", await s.ReadAsync("/listeonayi/proje/pulls?state=merged"));
    }

    [Fact]
    public async Task Does_not_count_the_approval_of_who_is_gone()
    {
        using var s = await PrepareAsync("ayrilan", "1");
        using var writer = await JoinAsync(s, "ayrilanyazar", AccessLevel.Write);
        await s.SayAsync(writer, "Approved");
        Assert.Contains("Gereken 1 onay var.", await s.ReadAsync());

        var id = await app.WithServiceAsync((AppDbContext db) => db.Users.Where(u => u.Username == "ayrilanyazar").Select(u => u.Id).SingleAsync());
        await app.WithServiceAsync((AccountService accounts) => accounts.SetActiveAsync(id, false));
        Assert.Contains("Merge için 1 onay gerekiyor, henüz yok.", await s.ReadAsync());
        Assert.Equal(HttpStatusCode.OK, (await s.MergeAsync()).StatusCode);
    }

    [Fact]
    public async Task The_rule_takes_only_what_it_offers_and_can_be_lifted()
    {
        using var s = await PrepareAsync("kuralgeri", "5");
        var rule = await app.WithServiceAsync((AppDbContext db) => db.BranchRules.SingleAsync(r => r.RepositoryId == s.Repo.Id));
        async Task<HttpStatusCode> SetAsync(WebClient who, string approvals) =>
            (await who.PostAsync("/kuralgeri/proje/settings", "SetRuleApprovals", ("ruleId", $"{rule.Id}"), ("approvals", approvals))).StatusCode;

        Assert.Equal(HttpStatusCode.OK, await SetAsync(s.Owner, "6"));
        Assert.Equal(HttpStatusCode.BadRequest, await SetAsync(s.Owner, "-1"));
        Assert.Equal(HttpStatusCode.BadRequest, await SetAsync(s.Owner, ""));
        Assert.Equal(5, await app.WithServiceAsync((AppDbContext db) => db.BranchRules.Where(r => r.Id == rule.Id).Select(r => r.Approvals).SingleAsync()));

        Assert.Equal(HttpStatusCode.Redirect, await SetAsync(s.Owner, "push"));
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "yeni:main");

        // What was overwritten while the rule was off cannot be put back with a button while it is on.
        await s.Git.DoAsync(s.Work, "push", "-q", "--force", "origin", "main");
        var id = await app.WithServiceAsync((AppDbContext db) =>
            db.PushedRefs.Where(r => r.Push.RepositoryId == s.Repo.Id && r.KeptAs != null).Select(r => r.Id).SingleAsync());
        Assert.Equal(HttpStatusCode.Redirect, await SetAsync(s.Owner, "0"));
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Owner.PostAsync("/kuralgeri/proje/pushes", "Undo", ("id", $"{id}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, await SetAsync(s.Owner, "push"));
        Assert.Equal(HttpStatusCode.Redirect, (await s.Owner.PostAsync("/kuralgeri/proje/pushes", "Undo", ("id", $"{id}"))).StatusCode);
    }

    [Fact]
    public async Task Who_wrote_the_code_cannot_say_that_it_passed()
    {
        using var s = await PrepareAsync("kendikontrol", "0");
        using var writer = await JoinAsync(s, "kendikontrolyazar", AccessLevel.Write);
        await app.GrantAsync(s.Repo, await app.AddUserAsync("kendikontrolci"), AccessLevel.Write);
        var rule = await app.WithServiceAsync((AppDbContext db) => db.BranchRules.Where(r => r.RepositoryId == s.Repo.Id).Select(r => r.Id).SingleAsync());
        await s.Owner.PostAsync("/kendikontrol/proje/settings", "SetRuleApprovals", ("ruleId", $"{rule}"), ("approvals", "0"), ("checks", "test"));
        using var git = new GitClient(app.BaseAddress, "kendikontrolyazar", app.TokenOf("kendikontrolyazar"));
        var work = await git.CloneAsync("kendikontrol", "proje");
        await git.DoAsync(work, "switch", "-q", "yeni");
        await git.CommitAsync(work, "c.txt", "bozuk\n", "bir şey daha");
        await git.DoAsync(work, "push", "-q", "origin", "yeni");
        await s.Git.DoAsync(s.Work, "pull", "-q", "origin", "yeni");

        // Neither before the build server has said something, nor after it.
        Assert.Equal(OpStatus.Ok, await ReportAsync("kendikontrolyazar", CheckState.Success));
        Assert.Contains("test (sonucu kodu gönderen bildirdi, sayılmaz)", await s.ReadAsync());
        Assert.Equal(HttpStatusCode.OK, (await s.MergeAsync()).StatusCode);
        Assert.Equal(OpStatus.Ok, await ReportAsync("kendikontrolci", CheckState.Failure));
        Assert.Equal(OpStatus.Invalid, await ReportAsync("kendikontrolyazar", CheckState.Success));
        Assert.Contains("gerekiyor: test (başarısız).", await s.ReadAsync());

        // The owner can change the rule as well, so nothing is won by doubting the owner.
        Assert.Equal(OpStatus.Ok, await ReportAsync("kendikontrol", CheckState.Pending));
        Assert.Equal(OpStatus.Invalid, await ReportAsync("kendikontrolci", CheckState.Failure));
        Assert.Equal(OpStatus.Ok, await ReportAsync("kendikontrol", CheckState.Success));
        Assert.Contains("Gereken kontroller geçti.", await s.ReadAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await s.MergeAsync()).StatusCode);

        async Task<OpStatus> ReportAsync(string name, CheckState state)
        {
            var commit = await s.TipAsync();
            var user = await app.WithServiceAsync((AppDbContext db) => db.Users.SingleAsync(u => u.Username == name));
            var repo = await app.WithServiceAsync((AccessService access) => access.FindAsync(user, s.Repo.Id));
            return (await app.WithServiceAsync((CheckService checks) => checks.SaveAsync(user, repo!, commit, "test", state, "", null))).Status;
        }
    }

    [Fact]
    public async Task Checks_must_pass_on_the_last_commit()
    {
        using var s = await PrepareAsync("kontrolsart", "0");
        var rule = await app.WithServiceAsync((AppDbContext db) => db.BranchRules.Where(r => r.RepositoryId == s.Repo.Id).Select(r => r.Id).SingleAsync());
        async Task<string> SaveAsync(string approvals, string checks) => WebUtility.HtmlDecode(await (await s.Owner.PostAsync(
            "/kontrolsart/proje/settings", "SetRuleApprovals", ("ruleId", $"{rule}"), ("approvals", approvals), ("checks", checks))).Content.ReadAsStringAsync());
        Assert.Contains("Önce \"Yalnızca PR ile\"", await SaveAsync("push", "test"));
        Assert.Contains("En çok 10 kontrol", await SaveAsync("0", string.Join('\n', Enumerable.Range(1, 11))));
        Assert.Empty(await SaveAsync("0", " test \r\nbiçim, kod\r\n\r\ntest"));
        Assert.Contains(">biçim, kod geçmeli</span>", await s.ReadAsync("/kontrolsart/proje/settings"));

        Assert.Contains("test (sonuç gelmedi), biçim, kod (sonuç gelmedi)", await s.ReadAsync());
        Assert.Contains("şu kontrollerin geçmesi gerekiyor", WebUtility.HtmlDecode(await (await s.MergeAsync()).Content.ReadAsStringAsync()));
        await ReportAsync("test", CheckState.Success);
        await ReportAsync("biçim, kod", CheckState.Pending);
        Assert.Contains("gerekiyor: biçim, kod (sürüyor).", await s.ReadAsync());
        await ReportAsync("biçim, kod", CheckState.Success);
        Assert.Contains("Gereken kontroller geçti.", await s.ReadAsync());

        // The results are of that commit only.
        await s.Git.CommitAsync(s.Work, "b.txt", "3\n", "üçüncü");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "yeni");
        Assert.Contains("test (sonuç gelmedi)", await s.ReadAsync());
        await ReportAsync("test", CheckState.Failure);
        await ReportAsync("biçim, kod", CheckState.Success);
        Assert.Contains("gerekiyor: test (başarısız).", await s.ReadAsync());
        Assert.Empty(await SaveAsync("1", "test\r\nbiçim, kod"));
        Assert.Contains("1 onay gerekiyor, henüz yok. Merge için şu kontrollerin geçmesi gerekiyor: test (başarısız).", await s.ReadAsync());
        Assert.Empty(await SaveAsync("0", "test\r\nbiçim, kod"));
        Assert.Equal(HttpStatusCode.OK, (await s.MergeAsync()).StatusCode);
        await ReportAsync("test", CheckState.Success);
        Assert.Equal(HttpStatusCode.Redirect, (await s.MergeAsync()).StatusCode);

        // The way back needs no emptying of the field first.
        Assert.Empty(await SaveAsync("push", "test\r\nbiçim, kod"));
        Assert.DoesNotContain("geçmeli</span>", await s.ReadAsync("/kontrolsart/proje/settings"));
        var audit = await app.WithServiceAsync((AppDbContext db) => db.AuditEntries.Where(e => e.RepoName == "kontrolsart/proje").Select(e => e.Text).ToListAsync());
        Assert.Contains("main kuralında şu kontrolleri zorunlu yaptı: test, biçim, kod", audit);
        Assert.Contains("main kuralında kontrol şartını kaldırdı", audit);

        async Task ReportAsync(string name, CheckState state)
        {
            var commit = await s.TipAsync();
            var user = await app.WithServiceAsync((AppDbContext db) => db.Users.SingleAsync(u => u.Username == s.Name));
            var repo = await app.WithServiceAsync((AccessService access) => access.FindAsync(user, s.Repo.Id));
            Assert.Equal(OpStatus.Ok, (await app.WithServiceAsync((CheckService checks) => checks.SaveAsync(user, repo!, commit, name, state, "", null))).Status);
        }
    }
}
