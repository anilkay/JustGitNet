using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

public sealed class PullTests(AppFixture app) : IClassFixture<AppFixture>
{
    private sealed record Setup(User Owner, Repository Repo, GitClient Git, string Work, WebClient Web) : IDisposable
    {
        public string Page => $"/{Owner.Username}/proje";

        public void Dispose()
        {
            Git.Dispose();
            Web.Dispose();
        }
    }

    /// <summary>main has a commit that "yeni" lacks, and "yeni" has two that main lacks.</summary>
    private async Task<Setup> PrepareAsync(string owner, bool conflict = false)
    {
        var user = await app.AddUserAsync(owner);
        var repo = await app.AddRepoAsync(user, "proje");
        var git = new GitClient(app.BaseAddress, owner, app.TokenOf(owner));
        var work = await git.CloneAsync(owner, "proje");
        await git.CommitAsync(work, "a.txt", "1\n2\n3\n", "ilk");
        await git.DoAsync(work, "switch", "-q", "-c", "yeni");
        await git.CommitAsync(work, "b.txt", "b\n", "b ekle");
        await git.CommitAsync(work, "a.txt", "1\n2\nüç\n", "üç yaz");
        await git.DoAsync(work, "switch", "-q", "main");
        await git.CommitAsync(work, conflict ? "a.txt" : "c.txt", "1\n2\nIII\n", "main ilerler");
        await git.DoAsync(work, "push", "-q", "origin", "main");
        await git.DoAsync(work, "push", "-q", "origin", "yeni");
        return new Setup(user, repo, git, work, await WebClient.LoggedInAsync(app, owner));
    }

    private static async Task<string> OpenAsync(Setup s, string title = "Üç artık yazıyla", string description = "", string source = "yeni", string into = "main", WebClient? as_ = null)
    {
        var response = await (as_ ?? s.Web).PostAsync($"{s.Page}/pulls/new?branch={source}&into={into}", "", ("title", title), ("description", description));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.ToString();
    }

    private Task<PullRequest> ReadAsync(Setup s, int number = 1) => app.WithServiceAsync((AppDbContext db) =>
        db.PullRequests.AsNoTracking().Include(p => p.Events.OrderBy(e => e.Id)).SingleAsync(p => p.RepositoryId == s.Repo.Id && p.Number == number));

    private async Task<string> GitAsync(Setup s, params string[] args)
    {
        var result = await app.Services.GetRequiredService<GitRunner>().RunAsync(["--git-dir", app.PathOf(s.Repo), .. args]);
        Assert.True(result.ExitCode == 0, result.Error);
        return result.Output.Trim();
    }

    private Task<string> TipAsync(Setup s, string branch) => GitAsync(s, "rev-parse", $"refs/heads/{branch}");

    private async Task<(string, string)[]> MergeFormAsync(Setup s, string way = "merge", bool delete = false) =>
        [("head", await TipAsync(s, "yeni")), ("way", way), ("deleteSource", delete ? "true" : "false")];

    private static string PlainText(string html) => Regex.Replace(Regex.Replace(html, "<[^>]+>", " "), @"\s+", " ");

    [Fact]
    public async Task Is_opened_and_shows_what_it_would_change()
    {
        using var s = await PrepareAsync("pracan");
        var form = await s.Web.GetTextAsync($"{s.Page}/pulls/new?branch=yeni");
        Assert.Contains("value=\"yeni\" maxlength", form); // Of several commits, none names the whole.
        Assert.Contains("Conflict yok", form);

        var page = await OpenAsync(s, "Üç <b>", "Çünkü **güzel**.\n\n<script>alert(1)</script> [x](javascript:alert(1)) [y](https://example.com/)");
        Assert.Equal($"{s.Page}/pulls/1", page);
        var response = await (await s.Web.GetAsync(page)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("<script>alert", response);
        Assert.DoesNotContain("href=\"javascript", response);
        Assert.Contains("<strong>güzel</strong>", response);
        Assert.Contains("href=\"https://example.com/\"", response);
        var text = await s.Web.GetTextAsync(page);
        Assert.Contains("Üç <b>", text);
        Assert.Contains("2 dosya değişir", text);
        Assert.Contains("b ekle", text);
        Assert.Contains("üç yaz", text);
        Assert.DoesNotContain("main ilerler", text);
        Assert.Contains("PR'lar (1)", text);

        var list = await s.Web.GetTextAsync($"{s.Page}/pulls");
        Assert.Contains($"{s.Page}/pulls/1\">Üç <b></a>", list);
        Assert.DoesNotContain("pulls/1\"", await s.Web.GetTextAsync($"{s.Page}/pulls?state=merged"));
        Assert.Contains($"{s.Page}/pulls/1\"", await s.Web.GetTextAsync("/"));
        Assert.Contains($"{s.Page}/pulls/1\"", await s.Web.GetTextAsync($"{s.Page}/branches"));
        Assert.Contains($"{s.Page}/pulls/1\"", await s.Web.GetTextAsync($"{s.Page}/merge-preview?branch=yeni"));
        Assert.Equal(HttpStatusCode.NotFound, (await s.Web.GetAsync($"{s.Page}/pulls/2")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Web.GetAsync($"{s.Page}/pulls/99999999999")).StatusCode);
    }

    [Fact]
    public async Task Cannot_be_opened_without_a_title_something_to_merge_or_twice()
    {
        using var s = await PrepareAsync("pracamaz");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main~1:refs/heads/eski");
        await s.Git.DoAsync(s.Work, "switch", "-q", "--orphan", "yabanci");
        await s.Git.CommitAsync(s.Work, "z.txt", "z", "başka kök");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "yabanci");

        async Task<string> RefusedAsync(string branch, string title, string description = "")
        {
            var response = await s.Web.PostAsync($"{s.Page}/pulls/new?branch={branch}&into=main", "", ("title", title), ("description", description));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await WebClient.TextAsync(response);
        }

        Assert.Contains("Başlık boş olamaz", await RefusedAsync("yeni", " \t"));
        var typed = await RefusedAsync("yeni", new string('a', PullService.MaxTitleLength + 1), "yazdıklarım");
        Assert.Contains($"en fazla {PullService.MaxTitleLength}", typed);
        Assert.Contains("yazdıklarım", typed);
        Assert.Contains("en fazla", await RefusedAsync("yeni", "a", new string('a', PullService.MaxTextLength + 1)));
        Assert.Contains("commit yok", await RefusedAsync("eski", "a"));
        Assert.Contains("PR açılamaz", await RefusedAsync("yabanci", "a"));
        Assert.Contains("PR açılamaz", await RefusedAsync("main", "a"));
        Assert.Equal(HttpStatusCode.NotFound, (await s.Web.PostAsync($"{s.Page}/pulls/new?branch=yok&into=main", "", ("title", "a"))).StatusCode);

        // At the same time, too.
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => s.Web.PostAsync($"{s.Page}/pulls/new?branch=yeni&into=main", "", ("title", "a"))));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Redirect);
        Assert.Contains("zaten açık bir PR var: #1", await RefusedAsync("yeni", "a"));

        // Different ones at the same time get different numbers.
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "yeni:refs/heads/y1", "yeni:refs/heads/y2", "yeni:refs/heads/y3", "yeni:refs/heads/y4");
        var pages = await Task.WhenAll(Enumerable.Range(1, 4).Select(i => OpenAsync(s, source: $"y{i}")));
        Assert.Equal(["2", "3", "4", "5"], pages.Select(page => page.Split('/')[^1]).Order());
    }

    [Fact]
    public async Task Merge_makes_the_same_commit_as_git_and_is_a_push()
    {
        using var s = await PrepareAsync("prmerge");
        var page = await OpenAsync(s, "Üç yazıyla", "Açıklama");
        var (main, source) = (await TipAsync(s, "main"), await TipAsync(s, "yeni"));

        Assert.Equal(HttpStatusCode.Redirect, (await s.Web.PostAsync(page, "Merge", await MergeFormAsync(s, delete: true))).StatusCode);

        var commit = await TipAsync(s, "main");
        Assert.Equal($"{main} {source}|prmerge|prmerge|Merge branch 'yeni' (#1)||Üç yazıyla", (await GitAsync(s, "log", "-1", "--format=%P|%an|%cn|%B", commit)).ReplaceLineEndings("|"));
        await s.Git.DoAsync(s.Work, "merge", "-q", "--no-ff", "-m", "aynısı", "yeni");
        Assert.Equal(await s.Git.DoAsync(s.Work, "rev-parse", "HEAD^{tree}"), await GitAsync(s, "rev-parse", $"{commit}^{{tree}}"));
        Assert.Equal("refs/heads/main", await GitAsync(s, "for-each-ref", "--format=%(refname)", "refs/heads"));

        var pull = await ReadAsync(s);
        Assert.Equal((PullState.Merged, main, source, commit), (pull.State, pull.BaseId, pull.HeadId, pull.MergeId));
        Assert.Equal([PullEventKind.Merged], pull.Events.Select(e => e.Kind));
        var text = PlainText(await s.Web.GetTextAsync(page));
        Assert.Contains("Merge edildi", text);
        Assert.Contains("2 dosya değişti", text);
        Assert.Contains("b ekle", text);
        Assert.DoesNotContain("Merge et ", text);
        Assert.Contains("PR'lar (0)", text);
        var pushes = PlainText(await s.Web.GetTextAsync($"{s.Page}/pushes"));
        Assert.Contains("main branch'ine 3 commit eklendi", pushes);
        Assert.Contains("yeni branch'i silindi", pushes);
        Assert.Contains("PR #1", pushes);

        // Every link of the page leads somewhere, although the branch is gone.
        foreach (var link in Regex.Matches(await s.Web.GetTextAsync(page), $"href=\"({s.Page}/(?:commit|files)/[^\"]+)\"").Select(m => m.Groups[1].Value).Distinct())
        {
            Assert.Equal(HttpStatusCode.OK, (await s.Web.GetAsync(link)).StatusCode);
        }

        await s.Git.DoAsync(s.Work, "fetch", "-q", "origin");
        Assert.Equal(commit, await s.Git.DoAsync(s.Work, "rev-parse", "origin/main"));
        Assert.Contains("artık açık değil", await WebClient.TextAsync(await s.Web.PostAsync(page, "Merge", ("head", source))));
        await app.AssertIntactAsync(s.Repo);
    }

    private async Task<OpResult> MergeLateAsync(Setup s, Func<Task> meanwhile)
    {
        var repo = app.PathOf(s.Repo);
        var branches = await app.Services.GetRequiredService<GitReader>().ListBranchesAsync(repo);
        return await app.WithServiceAsync<IServiceProvider, OpResult>(async services =>
        {
            var pulls = services.GetRequiredService<PullService>();
            var pull = (await pulls.FindAsync(s.Repo.Id, 1))!;
            var found = (await services.GetRequiredService<JustGitNet.Access.AccessService>().FindAsync(s.Owner, s.Repo.Id))!;
            var (source, target) = (branches.Single(b => b.Name == "yeni"), branches.Single(b => b.Name == "main"));
            await meanwhile();
            return await pulls.MergeAsync(s.Owner, found, repo, pull, source, target, source.Tip, squash: false, deleteSource: false);
        });
    }

    [Fact]
    public async Task A_commit_that_comes_while_it_is_merged_is_not_left_behind()
    {
        using var s = await PrepareAsync("prgecyarisi");
        await OpenAsync(s);
        var main = await TipAsync(s, "main");
        var result = await MergeLateAsync(s, async () =>
        {
            await s.Git.DoAsync(s.Work, "switch", "-q", "yeni");
            await s.Git.CommitAsync(s.Work, "d.txt", "d\n", "son anda");
            await s.Git.DoAsync(s.Work, "push", "-q", "origin", "yeni");
        });
        Assert.Contains("yeni commit geldi", result.Message);
        Assert.Equal(main, await TipAsync(s, "main"));
    }

    [Fact]
    public async Task What_was_closed_meanwhile_is_not_merged()
    {
        using var s = await PrepareAsync("prkapandi");
        var page = await OpenAsync(s);
        var main = await TipAsync(s, "main");
        var result = await MergeLateAsync(s, async () => await s.Web.PostAsync(page, "Close"));
        Assert.Contains("artık açık değil", result.Message);
        Assert.Equal(main, await TipAsync(s, "main"));
    }

    [Fact]
    public async Task A_description_makes_nobody_an_author()
    {
        using var s = await PrepareAsync("prsahteyazar");
        var page = await OpenAsync(s, "Üç yazıyla", "Neden: gerekti\n\nCo-authored-by: Sahte <sahte@example.com>\nsigned-off-by : Sahte <sahte@example.com>");
        Assert.Equal(HttpStatusCode.Redirect, (await s.Web.PostAsync(page, "Merge", await MergeFormAsync(s, "squash"))).StatusCode);
        Assert.Equal("", await GitAsync(s, "log", "-1", "--format=%(trailers)", "main"));
        Assert.Contains("> Co-authored-by: Sahte", await GitAsync(s, "log", "-1", "--format=%B", "main"));
    }

    [Fact]
    public async Task Squash_makes_one_commit_by_the_author_of_the_work()
    {
        using var s = await PrepareAsync("prsquash");
        await app.AddUserAsync("prkapatan", admin: true);
        using var admin = await WebClient.LoggedInAsync(app, "prkapatan");
        var page = await OpenAsync(s, "Üç yazıyla", "Satır 1\r\nSatır 2");
        var main = await TipAsync(s, "main");

        Assert.Equal(HttpStatusCode.Redirect, (await admin.PostAsync(page, "Merge", await MergeFormAsync(s, "squash"))).StatusCode);

        Assert.Equal(
            $"{main}|prsquash|prkapatan|Üç yazıyla (#1)||Satır 1|Satır 2",
            (await GitAsync(s, "log", "-1", "--format=%P|%an|%cn|%B", "main")).ReplaceLineEndings("|"));
        Assert.Equal("üç", (await GitAsync(s, "show", "main:a.txt")).Split('\n')[2]);
        Assert.Equal(PullState.Merged, (await ReadAsync(s)).State);
        Assert.NotEmpty(await TipAsync(s, "yeni"));
    }

    [Fact]
    public async Task Conflict_is_shown_and_not_merged_until_it_is_solved()
    {
        using var s = await PrepareAsync("prconflict", conflict: true);
        var page = await OpenAsync(s);
        var main = await TipAsync(s, "main");
        var text = await s.Web.GetTextAsync(page);
        Assert.Contains("Conflict var: 1 dosya", text);
        Assert.DoesNotContain("handler=Merge", text);

        Assert.Contains("Conflict var", await WebClient.TextAsync(await s.Web.PostAsync(page, "Merge", await MergeFormAsync(s))));
        Assert.Equal((main, PullState.Open), (await TipAsync(s, "main"), (await ReadAsync(s)).State));

        await s.Git.DoAsync(s.Work, "switch", "-q", "yeni");
        await s.Git.DoAsync(s.Work, "merge", "-q", "-X", "ours", "-m", "çözüldü", "main");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "yeni");
        Assert.Contains("Conflict yok", await s.Web.GetTextAsync(page));
        Assert.Equal(HttpStatusCode.Redirect, (await s.Web.PostAsync(page, "Merge", await MergeFormAsync(s))).StatusCode);
        Assert.Contains("Merge edildi", await s.Web.GetTextAsync(page));
    }

    [Fact]
    public async Task What_the_user_has_not_seen_is_neither_merged_nor_approved()
    {
        using var s = await PrepareAsync("prbakarken");
        await app.AddUserAsync("prbakan", admin: true);
        using var reviewer = await WebClient.LoggedInAsync(app, "prbakan");
        var page = await OpenAsync(s);
        var (main, seen) = (await TipAsync(s, "main"), await TipAsync(s, "yeni"));
        Assert.Equal(HttpStatusCode.Redirect, (await reviewer.PostAsync(page, "Say", ("kind", "Approved"), ("head", seen))).StatusCode);
        Assert.DoesNotContain("eski hâli için</span>", await s.Web.GetTextAsync(page));

        await s.Git.DoAsync(s.Work, "switch", "-q", "yeni");
        await s.Git.CommitAsync(s.Work, "d.txt", "d", "sonradan");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "yeni");

        Assert.Contains("yeni commit geldi", await WebClient.TextAsync(await s.Web.PostAsync(page, "Merge", ("head", seen))));
        Assert.Contains("yeni commit geldi", await WebClient.TextAsync(await reviewer.PostAsync(page, "Say", ("kind", "Approved"), ("head", seen))));
        Assert.Equal(main, await TipAsync(s, "main"));
        Assert.Contains("eski hâli için</a>", await s.Web.GetTextAsync(page));
    }

    [Fact]
    public async Task Rights_are_those_of_a_push()
    {
        using var s = await PrepareAsync("pryetki");
        var (reader, writer, stranger) = (await app.AddUserAsync("proku"), await app.AddUserAsync("pryaz"), await app.AddUserAsync("pryabanci"));
        await app.GrantAsync(s.Repo, reader, AccessLevel.Read);
        await app.GrantAsync(s.Repo, writer, AccessLevel.Write);
        await app.AddRuleAsync(s.Repo, "main");
        using var read = await WebClient.LoggedInAsync(app, "proku");
        using var write = await WebClient.LoggedInAsync(app, "pryaz");
        using var other = await WebClient.LoggedInAsync(app, "pryabanci");

        foreach (var address in new[] { "/pulls", "/pulls/new", "/pulls/1" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(s.Page + address)).StatusCode);
        }

        // Who may read may ask and talk, but not merge or manage what others asked for.
        await OpenAsync(s, "okuyandan", as_: read);
        await OpenAsync(s, "sahibinden", source: "main", into: "yeni");
        var (first, second) = ($"{s.Page}/pulls/1", $"{s.Page}/pulls/2");
        Assert.Equal(HttpStatusCode.Redirect, (await read.PostAsync(second, "Say", ("kind", "Comment"), ("text", "selam"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await read.PostAsync(first, "Edit", ("title", "okuyandan 2"))).StatusCode);
        foreach (var (handler, form) in new (string, (string, string)[])[] { ("Edit", [("title", "x")]), ("Close", []), ("Merge", [("head", await TipAsync(s, "main"))]) })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await read.PostAsync(second, handler, form)).StatusCode);
        }

        // A rule keeps the writer from main, but not from the other branch.
        var main = await TipAsync(s, "main");
        Assert.Contains("push yetkisi olan biri merge edebilir", await write.GetTextAsync(first));
        Assert.Equal(HttpStatusCode.Forbidden, (await write.PostAsync(first, "Merge", await MergeFormAsync(s))).StatusCode);
        Assert.Equal(main, await TipAsync(s, "main"));
        Assert.Equal(HttpStatusCode.Redirect, (await write.PostAsync(second, "Merge", ("head", main))).StatusCode);

        // Without force permission, the wish to delete the branch is not granted.
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main:refs/heads/temel", "main:refs/heads/is");
        await s.Git.CommitAsync(s.Work, "e.txt", "e", "iş");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main:is");
        var third = await OpenAsync(s, source: "is", into: "temel");
        Assert.DoesNotContain("deleteSource", await write.GetTextAsync(third));
        await write.PostAsync(third, "Merge", ("head", await TipAsync(s, "is")), ("deleteSource", "true"));
        Assert.NotEmpty(await TipAsync(s, "is"));
        Assert.Equal(PullState.Merged, (await ReadAsync(s, 3)).State);

        // In an archive everything stays as it is.
        await s.Web.PostAsync($"{s.Page}/settings", "Archive", ("value", "true"));
        Assert.DoesNotContain("handler=", await s.Web.GetTextAsync(first));
        foreach (var (handler, form) in new (string, (string, string)[])[]
                 { ("Edit", [("title", "x")]), ("Close", []), ("Merge", await MergeFormAsync(s)), ("Say", [("kind", "Comment"), ("text", "x")]) })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await s.Web.PostAsync(first, handler, form)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await s.Web.GetAsync($"{s.Page}/pulls/new")).StatusCode);
    }

    [Fact]
    public async Task Comments_and_reviews_are_listed_and_comments_can_be_deleted()
    {
        using var s = await PrepareAsync("pryorum");
        var guest = await app.AddUserAsync("prmisafir");
        await app.GrantAsync(s.Repo, guest, AccessLevel.Read);
        using var visitor = await WebClient.LoggedInAsync(app, "prmisafir");
        var page = await OpenAsync(s);
        var head = await TipAsync(s, "yeni");

        async Task SayAsync(WebClient who, string kind, string text) =>
            Assert.Equal(HttpStatusCode.Redirect, (await who.PostAsync(page, "Say", ("kind", kind), ("text", text), ("head", head))).StatusCode);

        await SayAsync(visitor, "ChangesRequested", "`c.txt` eksik");
        Assert.Contains("değişiklik istendi", await s.Web.GetTextAsync($"{s.Page}/pulls"));
        await SayAsync(s.Web, "Comment", "<i>ekledim</i>");
        await SayAsync(visitor, "Approved", "");
        var text = await s.Web.GetTextAsync(page);
        Assert.Contains("<code>c.txt</code> eksik", text);
        Assert.DoesNotContain("<i>ekledim", await (await s.Web.GetAsync(page)).Content.ReadAsStringAsync());
        var list = await s.Web.GetTextAsync($"{s.Page}/pulls");
        Assert.Contains("1 onay", list);
        Assert.Contains("2 yorum", list);
        Assert.DoesNotContain("değişiklik istendi", list);

        Assert.Contains("Kendi PR'ınızı", await WebClient.TextAsync(await s.Web.PostAsync(page, "Say", ("kind", "Approved"), ("head", head))));
        Assert.Contains("boş olamaz", await WebClient.TextAsync(await visitor.PostAsync(page, "Say", ("kind", "Comment"), ("text", " "))));
        Assert.Contains("Neyin değişmesi", await WebClient.TextAsync(await visitor.PostAsync(page, "Say", ("kind", "ChangesRequested"), ("head", head))));
        Assert.Contains("en fazla", await WebClient.TextAsync(await visitor.PostAsync(page, "Say", ("kind", "Comment"), ("text", new string('a', PullService.MaxTextLength + 1)))));
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.PostAsync(page, "Say", ("kind", "Merged"), ("text", "x"))).StatusCode);

        var events = (await ReadAsync(s)).Events;
        Assert.Equal([PullEventKind.ChangesRequested, PullEventKind.Comment, PullEventKind.Approved], events.Select(e => e.Kind));
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.PostAsync(page, "DeleteComment", ("id", $"{events[1].Id}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.PostAsync(page, "DeleteComment", ("id", $"{events[0].Id}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.PostAsync(page, "DeleteComment", ("id", "999999"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await s.Web.PostAsync(page, "DeleteComment", ("id", $"{events[1].Id}"))).StatusCode);
        Assert.Equal(2, (await ReadAsync(s)).Events.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Merge_with_git_ends_it_too(bool fastForward)
    {
        using var s = await PrepareAsync("prelle" + (fastForward ? "f" : "m"));
        var page = await OpenAsync(s);
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main:refs/heads/baska");
        var (main, source) = (await TipAsync(s, "main"), await TipAsync(s, "yeni"));
        if (fastForward)
        {
            await s.Git.DoAsync(s.Work, "switch", "-q", "yeni");
            await s.Git.DoAsync(s.Work, "merge", "-q", "-m", "main'i al", "main");
            source = await s.Git.DoAsync(s.Work, "rev-parse", "HEAD");
            await s.Git.DoAsync(s.Work, "push", "-q", "origin", "yeni", "yeni:main");
        }
        else
        {
            // The branch goes in the same push.
            await s.Git.DoAsync(s.Work, "merge", "-q", "--no-ff", "-m", "elle", "yeni");
            await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main", ":yeni");
        }

        var pull = await ReadAsync(s);
        Assert.Equal((PullState.Merged, main, source, null), (pull.State, pull.BaseId, pull.HeadId, pull.MergeId));
        var text = PlainText(await s.Web.GetTextAsync(page));
        Assert.Contains("git ile merge etti", text);
        Assert.Contains("2 dosya değişti", text);
    }

    [Fact]
    public async Task A_branch_that_is_put_back_is_not_a_merge()
    {
        using var s = await PrepareAsync("prgeri");
        await OpenAsync(s);
        await s.Git.DoAsync(s.Work, "push", "-q", "--force", "origin", "main:yeni"); // Nothing is left to merge.
        await s.Git.CommitAsync(s.Work, "f.txt", "f", "devam");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main");
        Assert.Equal(PullState.Open, (await ReadAsync(s)).State);
        Assert.Contains("Merge edilecek bir şey yok", await s.Web.GetTextAsync($"{s.Page}/pulls/1"));
    }

    [Fact]
    public async Task Without_its_branch_it_is_closed_but_not_forgotten()
    {
        using var s = await PrepareAsync("prsilinen");
        var page = await OpenAsync(s);
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", ":yeni");
        Assert.Equal(PullState.Closed, (await ReadAsync(s)).State);
        await app.WithServiceAsync(async (AppDbContext db) => await db.PushedRefs.Where(r => r.Push.RepositoryId == s.Repo.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.KeptAs, (string?)null)));
        await GitAsync(s, "for-each-ref", "--format=delete %(refname)", PushLog.HiddenPrefix + "/kept");
        await GitAsync(s, "gc", "--quiet", "--prune=now");

        var html = await s.Web.GetTextAsync(page);
        Assert.Contains("2 dosya değişecekti", PlainText(html));
        Assert.Contains("b ekle", html);
        Assert.DoesNotContain($"{s.Page}/commit/", html); // Such commits have no page.
        Assert.Contains("branch'i artık yok", await WebClient.TextAsync(await s.Web.PostAsync(page, "Reopen")));

        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "yeni");
        Assert.Equal(HttpStatusCode.Redirect, (await s.Web.PostAsync(page, "Reopen")).StatusCode);
        Assert.Equal(PullState.Open, (await ReadAsync(s)).State);

        // Closed by hand, and another one is opened for the same branches meanwhile.
        Assert.Equal(HttpStatusCode.Redirect, (await s.Web.PostAsync(page, "Close")).StatusCode);
        Assert.Contains("artık açık değil", await WebClient.TextAsync(await s.Web.PostAsync(page, "Close")));
        await OpenAsync(s, "ikinci");
        Assert.Contains("başka bir PR açık: #2", await WebClient.TextAsync(await s.Web.PostAsync(page, "Reopen")));
        Assert.Contains("Yeniden aç", await s.Web.GetTextAsync(page));

        var client = await s.Git.DoAsync(s.Work, "ls-remote", "origin");
        Assert.DoesNotContain(PushLog.HiddenPrefix, client);
    }

    [Fact]
    public async Task Merging_one_ends_others_it_contains_and_two_clicks_merge_once()
    {
        using var s = await PrepareAsync("priki");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "yeni~1:refs/heads/yarim");
        await OpenAsync(s, "yarım", source: "yarim");
        var page = await OpenAsync(s, "bütün");
        var form = await MergeFormAsync(s);
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => s.Web.PostAsync(page, "Merge", form)));
        Assert.Equal("1", await GitAsync(s, "rev-list", "--count", "--merges", "main"));
        Assert.Equal((PullState.Merged, PullState.Merged), ((await ReadAsync(s)).State, (await ReadAsync(s, 2)).State));
        Assert.Single((await ReadAsync(s, 2)).Events);
    }

    [Fact]
    public async Task First_push_of_a_branch_tells_where_to_ask_for_its_merge()
    {
        using var s = await PrepareAsync("prdavet");
        await s.Git.DoAsync(s.Work, "branch", "iş/yeni", "yeni");
        var first = await s.Git.RunAsync(s.Work, "push", "origin", "iş/yeni");
        var address = Regex.Match(first.Error, @"PR açmak için: (\S+)").Groups[1].Value;
        Assert.StartsWith(app.BaseAddress.ToString(), address);
        Assert.Contains("PR aç", await s.Web.GetTextAsync(new Uri(address).PathAndQuery));
        await s.Git.CommitAsync(s.Work, "g.txt", "g", "g");
        Assert.DoesNotContain("PR açmak", (await s.Git.RunAsync(s.Work, "push", "origin", "main")).Error);
        await app.AddRepoAsync(s.Owner, "bos");
        Assert.DoesNotContain("PR açmak", (await s.Git.RunAsync(s.Work, "push", s.Git.UrlOf("prdavet", "bos"), "main")).Error);
    }
}

public sealed class PullMessageTests(OutsideFixture app) : IClassFixture<OutsideFixture>
{
    [Fact]
    public async Task Webhooks_and_agents_hear_of_it()
    {
        var user = await app.AddUserAsync("prhaber");
        await app.AddRepoAsync(user, "proje");
        using var git = new GitClient(app.BaseAddress, "prhaber", app.TokenOf("prhaber"));
        using var web = await WebClient.LoggedInAsync(app, "prhaber");
        await using var receiver = await Receiver.StartAsync();
        var work = await git.CloneAsync("prhaber", "proje");
        await git.CommitAsync(work, "a.txt", "1", "ilk");
        await git.DoAsync(work, "push", "-q", "origin", "main");
        await git.CommitAsync(work, "b.txt", "iki", "ikinci");
        await git.DoAsync(work, "push", "-q", "origin", "main:dev");
        await web.PostAsync("/prhaber/proje/settings", "AddWebhook", ("url", receiver.Url + "/hook"));

        await web.PostAsync("/prhaber/proje/pulls/new?branch=dev&into=main", "", ("title", "İkinci"), ("description", "Açıklama"));
        var head = await git.DoAsync(work, "rev-parse", "HEAD");

        async Task<JsonElement> NextAsync(string name)
        {
            var message = await receiver.NextAsync();
            Assert.Equal(name, message.Headers["X-GitHub-Event"]);
            return JsonDocument.Parse(message.Body).RootElement;
        }

        var opened = await NextAsync("pull_request");
        Assert.Equal(("opened", 1), (opened.GetProperty("action").GetString(), opened.GetProperty("number").GetInt32()));
        var pull = opened.GetProperty("pull_request");
        Assert.Equal(("İkinci", "open", false), (pull.GetProperty("title").GetString(), pull.GetProperty("state").GetString(), pull.GetProperty("merged").GetBoolean()));
        Assert.Equal($"{app.BaseAddress}prhaber/proje/pulls/1", pull.GetProperty("html_url").GetString());
        Assert.Equal(("dev", head), (pull.GetProperty("head").GetProperty("ref").GetString(), pull.GetProperty("head").GetProperty("sha").GetString()));

        await web.PostAsync("/prhaber/proje/pulls/1", "Merge", ("head", head));
        Assert.Equal("refs/heads/main", (await NextAsync("push")).GetProperty("ref").GetString());
        var closed = await NextAsync("pull_request");
        Assert.Equal(("closed", true), (closed.GetProperty("action").GetString(), closed.GetProperty("pull_request").GetProperty("merged").GetBoolean()));
    }
}
