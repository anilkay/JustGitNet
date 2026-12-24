using System.Net;
using System.Text.RegularExpressions;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

public sealed class PushLogTests(AppFixture app) : IClassFixture<AppFixture>
{
    private sealed record Setup(User Owner, Repository Repo, GitClient Git, string Work, string Page) : IDisposable
    {
        public void Dispose() => Git.Dispose();
    }

    /// <summary>A repository with commits 1 to 3 on main.</summary>
    private async Task<Setup> PrepareAsync(string owner)
    {
        var user = await app.AddUserAsync(owner);
        var repo = await app.AddRepoAsync(user, "proje");
        var git = new GitClient(app.BaseAddress, owner, app.TokenOf(owner));
        var work = await git.CloneAsync(owner, "proje");
        for (var i = 1; i <= 3; i++)
        {
            await git.CommitAsync(work, "a.txt", $"{i}\n", $"commit {i}");
        }

        await git.DoAsync(work, "push", "-q", "origin", "main");
        return new Setup(user, repo, git, work, $"/{owner}/proje/pushes");
    }

    private Task<List<Push>> ListAsync(Setup s) => app.WithServiceAsync((AppDbContext db) =>
        db.Pushes.AsNoTracking().Include(p => p.User).Include(p => p.Refs.OrderBy(r => r.Id)).Where(p => p.RepositoryId == s.Repo.Id).OrderBy(p => p.Id).ToListAsync());

    private async Task<string> GitAsync(Setup s, params string[] args)
    {
        var result = await app.Services.GetRequiredService<GitRunner>().RunAsync(["--git-dir", app.PathOf(s.Repo), .. args]);
        Assert.True(result.ExitCode == 0, result.Error);
        return result.Output.Trim();
    }

    private async Task<string> KeptAsync(Setup s) => await GitAsync(s, "for-each-ref", "--format=%(objectname)", PushLog.HiddenPrefix);

    /// <summary>What git would do by itself after weeks.</summary>
    private Task CleanUpAsync(Setup s) => GitAsync(s, "gc", "--quiet", "--prune=now");

    private static async Task ForceAsync(Setup s, string message = "yeni")
    {
        await s.Git.DoAsync(s.Work, "reset", "-q", "--hard", "HEAD~2");
        await s.Git.CommitAsync(s.Work, "b.txt", message, message);
        await s.Git.DoAsync(s.Work, "push", "-q", "--force", "origin", "main");
    }

    [Fact]
    public async Task Home_page_tells_the_latest_pushes_to_repositories_the_user_may_open()
    {
        using var s = await PrepareAsync("sonlar");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main:refs/heads/yan", "main:refs/heads/öteki");
        await s.Git.CommitAsync(s.Work, "a.txt", "4\n", "commit 4");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main");
        await ForceAsync(s);
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", ":yan");
        using var other = await PrepareAsync("sonbaska");

        async Task<string[]> Read(string user)
        {
            using var browser = await WebClient.LoggedInAsync(app, user);
            return [.. Regex.Matches(await browser.GetTextAsync("/"), "class=\"recent-text\">(.*?)</span>").Select(m => WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, "<.*?>", "")))];
        }

        Assert.Equal(
            ["sonlar, sonlar/proje reposunda yan branch'ini sildi",
             "sonlar, sonlar/proje reposunda main branch'ine force push yaptı",
             "sonlar, sonlar/proje reposunda main branch'ine 1 commit ekledi",
             "sonlar, sonlar/proje reposunda yan branch'ini açtı (ve 1 değişiklik daha)",
             "sonlar, sonlar/proje reposunda main branch'ini açtı"],
            await Read("sonlar"));
        Assert.Equal(["sonbaska, sonbaska/proje reposunda main branch'ini açtı"], await Read("sonbaska"));
        await app.GrantAsync(other.Repo, s.Owner, AccessLevel.Read);
        Assert.StartsWith("sonbaska, sonbaska/proje ", (await Read("sonlar"))[0]);
        await app.AddUserAsync("sonyabanci");
        Assert.Empty(await Read("sonyabanci"));
    }

    [Fact]
    public async Task Every_push_is_listed_with_what_it_changed()
    {
        using var s = await PrepareAsync("kayit");
        var first = await s.Git.DoAsync(s.Work, "rev-parse", "HEAD");
        await s.Git.CommitAsync(s.Work, "a.txt", "4\n", "commit 4");
        await s.Git.DoAsync(s.Work, "tag", "-a", "v1", "-m", "bir");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main", "main:refs/heads/iş/a", "v1");
        await ForceAsync(s);
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", ":iş/a");
        await s.Git.DoAsync(s.Work, "tag", "-f", "v1");
        await s.Git.DoAsync(s.Work, "push", "-q", "--force", "origin", "v1");
        var last = await s.Git.DoAsync(s.Work, "rev-parse", "HEAD");

        var pushes = await ListAsync(s);
        Assert.All(pushes, p => Assert.Equal(s.Owner.Id, p.UserId));
        Assert.All(pushes, p => Assert.InRange(DateTimeOffset.UtcNow - p.PushedAt, TimeSpan.Zero, TimeSpan.FromMinutes(1)));
        Assert.Equal(
            [
                ["refs/heads/main Created  "],
                ["refs/heads/iş/a Created  ", "refs/heads/main Updated 1 0", "refs/tags/v1 Created  "],
                ["refs/heads/main Rewritten 1 2"],
                ["refs/heads/iş/a Deleted  0"],
                ["refs/tags/v1 Rewritten 1 2"],
            ],
            pushes.Select(p => p.Refs.Select(r => $"{r.RefName} {r.Change} {r.Added} {r.Lost}").Order(StringComparer.Ordinal).ToArray()));
        Assert.Null(pushes[0].Refs[0].OldId);
        Assert.Equal(first, pushes[0].Refs[0].NewId);
        Assert.Equal(last, pushes[2].Refs[0].NewId);
        Assert.Null(pushes[3].Refs[0].NewId);

        using var browser = await WebClient.LoggedInAsync(app, "kayit");
        var page = Regex.Replace(Regex.Replace(await browser.GetTextAsync(s.Page), "<[^>]+>", " "), @"\s+", " ");
        Assert.Contains("main branch'i açıldı", page);
        Assert.Contains("main branch'ine 1 commit eklendi", page);
        Assert.Contains("v1 tag'i eklendi", page);
        Assert.Contains("main branch'ine force push yapıldı", page);
        Assert.Contains("2 commit çıktı, 1 commit girdi", page);
        Assert.Contains("iş/a branch'i silindi", page);
        Assert.Contains("v1 tag'i başka yere taşındı", page);

        // Every link leads somewhere, although some of the commits are gone.
        var html = await browser.GetTextAsync(s.Page);
        var links = Regex.Matches(html, @"/kayit/proje/commit/[0-9a-f]{40}").Select(m => m.Value).Distinct().ToList();
        Assert.NotEmpty(links);
        foreach (var link in links)
        {
            Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(link)).StatusCode);
        }
    }

    [Fact]
    public async Task What_git_or_a_rule_refuses_is_not_a_push()
    {
        using var s = await PrepareAsync("ret");
        var writer = await app.AddUserAsync("retci");
        await app.GrantAsync(s.Repo, writer, AccessLevel.Write);
        await app.AddRuleAsync(s.Repo, "korumali");
        var before = await app.WithServiceAsync((AppDbContext db) => db.Repositories.Where(r => r.Id == s.Repo.Id).Select(r => r.LastPushAt).SingleAsync());

        using var git = new GitClient(app.BaseAddress, "retci", app.TokenOf("retci"));
        var work = await git.CloneAsync("ret", "proje");
        await git.DoAsync(work, "reset", "-q", "--hard", "HEAD~1");
        Assert.NotEqual(0, (await git.RunAsync(work, "push", "--force", "origin", "main")).ExitCode);
        Assert.NotEqual(0, (await git.RunAsync(work, "push", "origin", "main:korumali")).ExitCode);
        Assert.NotEqual(0, (await git.RunAsync(work, "push", "origin", ":main")).ExitCode);
        Assert.Single(await ListAsync(s));
        Assert.Empty(await KeptAsync(s));
        Assert.Equal(before, await app.WithServiceAsync((AppDbContext db) => db.Repositories.Where(r => r.Id == s.Repo.Id).Select(r => r.LastPushAt).SingleAsync()));

        // One of two is taken: only that one is recorded.
        Assert.NotEqual(0, (await git.RunAsync(work, "push", "--force", "origin", "main", "main:acik")).ExitCode);
        var last = (await ListAsync(s))[^1];
        Assert.Equal("retci", last.User.Username);
        Assert.Equal("refs/heads/acik", Assert.Single(last.Refs).RefName);
        Assert.Empty(await KeptAsync(s));
    }

    [Fact]
    public async Task A_force_push_can_be_undone_after_git_has_cleaned_up()
    {
        using var s = await PrepareAsync("geri");
        var old = await GitAsync(s, "rev-parse", "main");
        await ForceAsync(s);
        var forced = await GitAsync(s, "rev-parse", "main");
        await CleanUpAsync(s);
        Assert.Equal(old, await KeptAsync(s));

        using var browser = await WebClient.LoggedInAsync(app, "geri");
        Assert.Contains("Geri al</button>", await browser.GetTextAsync(s.Page));
        var change = (await ListAsync(s))[^1].Refs[0];
        Assert.Equal(HttpStatusCode.Redirect, (await browser.PostAsync(s.Page, "Undo", ("id", $"{change.Id}"))).StatusCode);
        Assert.Equal(old, await GitAsync(s, "rev-parse", "main"));
        await app.AssertIntactAsync(s.Repo);
        var undo = (await ListAsync(s))[^1];
        Assert.True(undo.IsUndo);
        Assert.Equal((2, 1), (undo.Refs[0].Added, undo.Refs[0].Lost));

        // Twice does nothing more, and the undo can be undone in turn.
        await CleanUpAsync(s);
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync(s.Page, "Undo", ("id", $"{change.Id}"))).StatusCode);
        Assert.Equal(old, await GitAsync(s, "rev-parse", "main"));
        Assert.Equal(HttpStatusCode.Redirect, (await browser.PostAsync(s.Page, "Undo", ("id", $"{undo.Refs[0].Id}"))).StatusCode);
        Assert.Equal(forced, await GitAsync(s, "rev-parse", "main"));
        await app.AssertIntactAsync(s.Repo);
    }

    [Fact]
    public async Task A_deleted_branch_and_a_moved_tag_come_back()
    {
        using var s = await PrepareAsync("silinen");
        await s.Git.DoAsync(s.Work, "switch", "-q", "-c", "özellik/bir");
        await s.Git.CommitAsync(s.Work, "c.txt", "c", "yalnız burada");
        await s.Git.DoAsync(s.Work, "tag", "-a", "v1", "-m", "bir");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "özellik/bir", "v1");
        var branch = await GitAsync(s, "rev-parse", "refs/heads/özellik/bir");
        var tag = await GitAsync(s, "rev-parse", "refs/tags/v1");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", ":özellik/bir", ":v1");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main:refs/tags/v1");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", ":v1");
        await CleanUpAsync(s);

        using var browser = await WebClient.LoggedInAsync(app, "silinen");
        var deleted = (await ListAsync(s))[2].Refs;
        Assert.Equal(1, deleted.Single(r => r.RefName.Contains("özellik")).Lost);
        foreach (var change in deleted)
        {
            Assert.Equal(HttpStatusCode.Redirect, (await browser.PostAsync(s.Page, "Undo", ("id", $"{change.Id}"))).StatusCode);
        }

        Assert.Equal(branch, await GitAsync(s, "rev-parse", "refs/heads/özellik/bir"));
        Assert.Equal(tag, await GitAsync(s, "rev-parse", "refs/tags/v1"));
        await app.AssertIntactAsync(s.Repo);
    }

    [Fact]
    public async Task Later_work_is_not_overwritten_but_the_old_commits_can_be_opened()
    {
        using var s = await PrepareAsync("sonraki");
        var old = await GitAsync(s, "rev-parse", "main");
        await ForceAsync(s);
        await s.Git.CommitAsync(s.Work, "d.txt", "d", "üstüne");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main");
        var now = await GitAsync(s, "rev-parse", "main");
        await CleanUpAsync(s);

        using var browser = await WebClient.LoggedInAsync(app, "sonraki");
        var html = await browser.GetTextAsync(s.Page);
        Assert.DoesNotContain("Geri al</button>", html);
        Assert.Contains("Eskisini branch olarak aç</button>", html);
        var id = $"{(await ListAsync(s)).Single(p => p.Refs[0].Change == RefChange.Rewritten).Refs[0].Id}";
        Assert.Contains("yeniden değişmiş", await WebClient.TextAsync(await browser.PostAsync(s.Page, "Undo", ("id", id))));
        Assert.Equal(now, await GitAsync(s, "rev-parse", "main"));

        Assert.Equal(HttpStatusCode.Redirect, (await browser.PostAsync(s.Page, "Rescue", ("id", id))).StatusCode);
        Assert.Equal(old, await GitAsync(s, "rev-parse", $"main-kurtarilan-{old[..7]}"));
        Assert.Equal(now, await GitAsync(s, "rev-parse", "main"));
        Assert.DoesNotContain("Eskisini branch olarak aç", await browser.GetTextAsync(s.Page));
        Assert.Contains("zaten var", await WebClient.TextAsync(await browser.PostAsync(s.Page, "Rescue", ("id", id))));
    }

    [Fact]
    public async Task Undoing_needs_the_same_rights_as_the_push()
    {
        using var s = await PrepareAsync("haksiz");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main:dev", "main:korumali");
        await ForceAsync(s);
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", ":dev");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", ":korumali");
        await app.AddRuleAsync(s.Repo, "korumali");
        var pushes = await ListAsync(s);
        var (forced, deleted, ruled) = ($"{pushes[2].Refs[0].Id}", $"{pushes[3].Refs[0].Id}", $"{pushes[4].Refs[0].Id}");
        var refs = await GitAsync(s, "show-ref");

        await app.AddUserAsync("yabanci");
        var reader = await app.AddUserAsync("yalnizoku");
        await app.GrantAsync(s.Repo, reader, AccessLevel.Read);
        var writer = await app.AddUserAsync("yazar");
        await app.GrantAsync(s.Repo, writer, AccessLevel.Write);
        foreach (var (name, status) in new[] { ("yabanci", HttpStatusCode.NotFound), ("yalnizoku", HttpStatusCode.Forbidden) })
        {
            using var other = await WebClient.LoggedInAsync(app, name);
            foreach (var handler in new[] { "Undo", "Rescue" })
            {
                foreach (var id in new[] { forced, deleted, ruled })
                {
                    Assert.Equal(status, (await other.PostAsync(s.Page, handler, ("id", id))).StatusCode);
                }
            }

            if (name == "yalnizoku")
            {
                var html = await other.GetTextAsync(s.Page);
                Assert.Contains("force push", html);
                Assert.DoesNotContain("Geri al</button>", html);
                Assert.DoesNotContain("olarak aç</button>", html);
            }
            else
            {
                Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(s.Page)).StatusCode);
            }
        }

        using var browser = await WebClient.LoggedInAsync(app, "yazar");
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync(s.Page, "Undo", ("id", forced))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync(s.Page, "Undo", ("id", ruled))).StatusCode);
        Assert.Equal(refs, await GitAsync(s, "show-ref"));
        Assert.Single(Regex.Matches(await browser.GetTextAsync(s.Page), "Geri al</button>"));
        Assert.Equal(HttpStatusCode.Redirect, (await browser.PostAsync(s.Page, "Undo", ("id", deleted))).StatusCode);

        // An id from another repository is not found, even by someone who may do anything in this one.
        using var t = await PrepareAsync("baska");
        using var owner = await WebClient.LoggedInAsync(app, "baska");
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsync(t.Page, "Undo", ("id", forced))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsync(t.Page, "Rescue", ("id", forced))).StatusCode);
    }

    [Fact]
    public async Task Clients_neither_see_nor_change_what_is_kept()
    {
        using var s = await PrepareAsync("gizli");
        var old = await GitAsync(s, "rev-parse", "main");
        await ForceAsync(s);
        var name = (await ListAsync(s))[^1].Refs[0].KeptAs!;
        Assert.DoesNotContain("justgitnet", await s.Git.DoAsync(s.Work, "ls-remote", "origin"));
        Assert.DoesNotContain("justgitnet", await s.Git.DoAsync(s.Work, "-c", "protocol.version=0", "ls-remote", "origin"));
        foreach (var target in new[] { $":{name}", $"+main:{name}", "main:refs/justgitnet/kept/x", "main:refs/JustGitNet/kept/x", "main:refs/justgitnet" })
        {
            var result = await s.Git.RunAsync(s.Work, "push", "origin", target);
            Assert.NotEqual(0, result.ExitCode);
        }

        Assert.Equal(old, await KeptAsync(s));
    }

    [Fact]
    public async Task Old_commits_are_let_go_after_a_while()
    {
        using var s = await PrepareAsync("eski");
        await ForceAsync(s);
        var push = (await ListAsync(s))[^1];
        await app.WithServiceAsync((AppDbContext db) => db.Pushes.Where(p => p.Id == push.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.PushedAt, DateTimeOffset.UtcNow.AddDays(-PushLog.KeptDays - 1))));
        await s.Git.CommitAsync(s.Work, "e.txt", "e", "sonra");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main");

        Assert.Empty(await KeptAsync(s));
        await CleanUpAsync(s);
        var pushes = await ListAsync(s);
        Assert.Equal(3, pushes.Count);
        Assert.Null(pushes[1].Refs[0].KeptAs);
        using var browser = await WebClient.LoggedInAsync(app, "eski");
        var html = await browser.GetTextAsync(s.Page);
        Assert.Contains("force push", html);
        Assert.DoesNotContain("Geri al</button>", html);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.PostAsync(s.Page, "Undo", ("id", $"{pushes[1].Refs[0].Id}"))).StatusCode);
    }

    [Fact]
    public async Task A_push_of_very_many_refs_is_recorded_in_short()
    {
        using var s = await PrepareAsync("cok");
        var head = await s.Git.DoAsync(s.Work, "rev-parse", "HEAD");
        await s.Git.RunWithInputAsync(s.Work, string.Concat(Enumerable.Range(0, 250).Select(i => $"create refs/tags/t{i} {head}\n")), "update-ref", "--stdin");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "--tags");
        var push = (await ListAsync(s))[^1];
        Assert.Equal((PushLog.MaxRefs, 50), (push.Refs.Count, push.MoreRefs));
        using var browser = await WebClient.LoggedInAsync(app, "cok");
        Assert.Contains("ve 50 ref daha", await browser.GetTextAsync(s.Page));
    }

    [Fact]
    public async Task The_list_has_pages()
    {
        using var s = await PrepareAsync("sayfali");
        await app.WithServiceAsync((AppDbContext db) =>
        {
            db.Pushes.AddRange(Enumerable.Range(0, 40).Select(i => new Push
            {
                RepositoryId = s.Repo.Id, UserId = s.Owner.Id, PushedAt = DateTimeOffset.UtcNow,
                Refs = [new PushedRef { RefName = $"refs/heads/b{i}", NewId = new string('a', 40), Change = RefChange.Created }],
            }));
            return db.SaveChangesAsync();
        });
        using var browser = await WebClient.LoggedInAsync(app, "sayfali");
        var first = await browser.GetTextAsync(s.Page);
        Assert.Contains(">b39<", first);
        Assert.Contains(">b10<", first);
        Assert.DoesNotContain(">b9<", first);
        Assert.Contains(">b9<", await browser.GetTextAsync(s.Page + "?page=2"));
        Assert.Contains("Bu sayfada push yok", await browser.GetTextAsync(s.Page + "?page=2000000000"));
    }
}
