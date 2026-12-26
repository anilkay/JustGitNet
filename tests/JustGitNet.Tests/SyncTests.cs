using System.Net;
using JustGitNet.Data;
using JustGitNet.Outside;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace JustGitNet.Tests;

/// <summary>Changes that come back from the other server, which is this application itself with a repository of someone else.</summary>
public class SyncTests(OutsideFixture app) : IClassFixture<OutsideFixture>, IAsyncLifetime
{
    private User _user = null!;
    private User _other = null!;
    private Repository _repo = null!;
    private Repository _there = null!;
    private GitClient _git = null!;
    private GitClient _theirs = null!;
    private WebClient _web = null!;

    /// <summary>A clone of the repository here, and one of that there.</summary>
    private string _work = "";
    private string _far = "";

    private string Settings => $"/{_user.Username}/proje/settings";

    private string FarUrl => $"{app.BaseAddress}{_other.Username}/uzak.git";

    public async Task InitializeAsync()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        _user = await app.AddUserAsync("s" + id);
        _other = await app.AddUserAsync("u" + id);
        _repo = await app.AddRepoAsync(_user, "proje");
        _there = await app.AddRepoAsync(_other, "uzak");
        _git = new GitClient(app.BaseAddress, _user.Username, app.TokenOf(_user.Username));
        _theirs = new GitClient(app.BaseAddress, _other.Username, app.TokenOf(_other.Username));
        _web = await WebClient.LoggedInAsync(app, _user.Username);
        _far = await _theirs.CloneAsync(_other.Username, "uzak");
        await _theirs.CommitAsync(_far, "a.txt", "1", "ilk");
        await _theirs.DoAsync(_far, "tag", "-a", "v1", "-m", "sürüm");
        await _theirs.DoAsync(_far, "push", "--quiet", "origin", "main", "main:dev", "v1");
    }

    public Task DisposeAsync()
    {
        _git.Dispose();
        _theirs.Dispose();
        _web.Dispose();
        return Task.CompletedTask;
    }

    private Task<HttpResponseMessage> SetAsync(string direction, string? token = null, string? address = null) =>
        _web.PostAsync(Settings, "SetMirror", ("address", address ?? FarUrl), ("username", _other.Username), ("token", token ?? app.TokenOf(_other.Username)), ("direction", direction));

    private Task<Mirror> MirrorAsync() => app.WithServiceAsync((AppDbContext db) => db.Mirrors.AsNoTracking().SingleAsync(m => m.RepositoryId == _repo.Id));

    private Task<string> RefsAsync(Repository repo) =>
        _git.DoAsync(app.DataPath, "--git-dir", app.PathOf(repo), "for-each-ref", "--format=%(objectname) %(refname)", "refs/heads", "refs/tags");

    /// <summary>Presses the button and waits until that attempt is over.</summary>
    private async Task<Mirror> SyncAsync()
    {
        var before = (await MirrorAsync()).LastSyncAt;
        await _web.PostAsync(Settings, "SyncMirror");
        return await Eventually.GetAsync(MirrorAsync, mirror => mirror.LastSyncAt > before);
    }

    private async Task SameAsync()
    {
        await Eventually.GetAsync(async () => (await RefsAsync(_repo), await RefsAsync(_there)), both => both.Item1 == both.Item2 && both.Item1.Length > 0);
        await Eventually.GetAsync(MirrorAsync, mirror => mirror is { IsPending: false, LastError: null, LastSyncAt: not null });
    }

    private async Task StartAsync(string direction)
    {
        Assert.Equal(HttpStatusCode.Redirect, (await SetAsync(direction)).StatusCode);
        await SameAsync();
        _work = await _git.CloneAsync(_user.Username, "proje");
    }

    private Task<string> TipAsync(Repository repo, string branch) => _git.DoAsync(app.DataPath, "--git-dir", app.PathOf(repo), "rev-parse", "refs/heads/" + branch);

    [Fact]
    public async Task Both_sides_follow_each_other()
    {
        await StartAsync("both");

        await _theirs.CommitAsync(_far, "ş.txt", "2", "orada");
        await _theirs.DoAsync(_far, "push", "--quiet", "origin", "main", "main:refs/heads/yeni/ş");
        await SyncAsync();
        await SameAsync();

        await _git.DoAsync(_work, "pull", "--quiet", "origin", "main");
        await _git.CommitAsync(_work, "b.txt", "3", "burada");
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main", "main:refs/heads/bizim");
        await SameAsync();

        // Different branches on both sides at the same time.
        await _theirs.DoAsync(_far, "pull", "--quiet", "origin", "main");
        await _theirs.CommitAsync(_far, "c.txt", "4", "orada yine");
        await _theirs.DoAsync(_far, "push", "--quiet", "origin", "main:dev", "main:refs/tags/v2");
        await _git.CommitAsync(_work, "d.txt", "5", "burada yine");
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main");
        await SameAsync();
        Assert.NotEqual(await TipAsync(_repo, "main"), await TipAsync(_repo, "dev"));
        await app.AssertIntactAsync(_repo);
        await app.AssertIntactAsync(_there);
    }

    [Fact]
    public async Task Deletions_and_rewrites_go_both_ways_and_can_be_undone()
    {
        await StartAsync("both");
        var before = await TipAsync(_repo, "main");
        await _theirs.DoAsync(_far, "commit", "--amend", "--quiet", "-m", "başka");
        await _theirs.DoAsync(_far, "push", "--quiet", "--force", "origin", "main", ":dev", ":refs/tags/v1");
        await SyncAsync();
        await SameAsync();
        Assert.NotEqual(before, await TipAsync(_repo, "main"));

        // It is in the list of pushes, says where it came from, and the old commit is not lost.
        var page = await _web.GetTextAsync($"/{_user.Username}/proje/pushes");
        Assert.Contains("127.0.0.1 ile eşitlendi", page);
        var change = await app.WithServiceAsync((AppDbContext db) => db.PushedRefs.AsNoTracking().SingleAsync(r => r.Push.RepositoryId == _repo.Id && r.Change == RefChange.Rewritten && r.RefName == "refs/heads/main"));
        Assert.Equal((before, 1), (change.OldId, change.Lost));
        await _web.PostAsync($"/{_user.Username}/proje/pushes", "Undo", ("id", $"{change.Id}"));
        await SameAsync();
        Assert.Equal(before, await TipAsync(_there, "main"));

        await _git.DoAsync(_work, "push", "--quiet", "origin", "main:gecici");
        await SameAsync();
        await _git.DoAsync(_work, "push", "--quiet", "origin", ":gecici");
        await SameAsync();
    }

    [Fact]
    public async Task What_changed_on_both_sides_is_left_alone_until_someone_merges_it()
    {
        await StartAsync("both");
        await _theirs.CommitAsync(_far, "x.txt", "x", "orada");
        await _git.CommitAsync(_work, "y.txt", "y", "burada");
        await _theirs.DoAsync(_far, "push", "--quiet", "origin", "main", "main:refs/heads/baska");
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main");
        var mirror = await Eventually.GetAsync(MirrorAsync, m => m.LastError is not null);

        Assert.Equal("main: iki tarafta da değişmiş, üzerine yazılmadı", mirror.LastError);
        Assert.Equal(await _git.DoAsync(_work, "rev-parse", "HEAD"), await TipAsync(_repo, "main"));
        Assert.Equal(await _theirs.DoAsync(_far, "rev-parse", "HEAD"), await TipAsync(_there, "main"));
        Assert.Equal(await TipAsync(_there, "baska"), await TipAsync(_repo, "baska"));
        Assert.Contains("iki tarafta da değişmiş", await _web.GetTextAsync(Settings));

        // A merge on either side has both, so it can go to the other.
        await _git.DoAsync(_work, "fetch", "--quiet", "origin");
        await _git.DoAsync(_work, "merge", "--quiet", "--no-edit", "origin/baska");
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main");
        await SameAsync();
    }

    [Fact]
    public async Task A_change_wins_over_a_deletion()
    {
        await StartAsync("both");
        await _theirs.CommitAsync(_far, "x.txt", "x", "orada");
        await _theirs.DoAsync(_far, "push", "--quiet", "origin", "main:dev", ":refs/tags/v1");
        await _git.DoAsync(_work, "push", "--quiet", "origin", ":dev");
        await SyncAsync();
        await SameAsync();
        Assert.Equal(await _theirs.DoAsync(_far, "rev-parse", "HEAD"), await TipAsync(_repo, "dev"));
        Assert.DoesNotContain("refs/tags/v1", await RefsAsync(_repo));
    }

    [Fact]
    public async Task One_way_in_sends_nothing_and_keeps_what_is_only_here()
    {
        await StartAsync("in");
        var there = await RefsAsync(_there);
        await _git.CommitAsync(_work, "y.txt", "y", "burada");
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main:kendi", "main");
        var mirror = await SyncAsync();
        Assert.Null(mirror.LastError);
        Assert.Equal(there, await RefsAsync(_there));
        Assert.Equal(await TipAsync(_repo, "kendi"), await TipAsync(_repo, "main"));

        await _theirs.CommitAsync(_far, "x.txt", "x", "orada");
        await _theirs.DoAsync(_far, "push", "--quiet", "origin", "main", "main:dev");
        await SyncAsync();
        mirror = await Eventually.GetAsync(MirrorAsync, m => m.LastError is not null);
        Assert.Equal("main: iki tarafta da değişmiş, üzerine yazılmadı", mirror.LastError);
        Assert.Equal(await TipAsync(_there, "dev"), await TipAsync(_repo, "dev"));
        Assert.Contains("refs/heads/kendi", await RefsAsync(_repo));
    }

    [Fact]
    public async Task An_empty_repository_gets_everything_and_the_same_default_branch()
    {
        await _theirs.DoAsync(_far, "push", "--quiet", "origin", "main:refs/heads/asil");
        await _theirs.DoAsync(_far, "--git-dir", app.PathOf(_there), "symbolic-ref", "HEAD", "refs/heads/asil");
        await SetAsync("in");
        await SameAsync();
        Assert.Equal("refs/heads/asil", await _git.DoAsync(app.DataPath, "--git-dir", app.PathOf(_repo), "symbolic-ref", "HEAD"));
        Assert.NotNull((await app.WithServiceAsync((AppDbContext db) => db.Repositories.AsNoTracking().SingleAsync(r => r.Id == _repo.Id))).LastPushAt);

        // Renamed there: the old one goes only because the other side has a new default branch.
        await _theirs.DoAsync(_far, "push", "--quiet", "origin", "main:refs/heads/yeniad");
        await _theirs.DoAsync(_far, "--git-dir", app.PathOf(_there), "symbolic-ref", "HEAD", "refs/heads/yeniad");
        await _theirs.DoAsync(_far, "push", "--quiet", "origin", ":asil");
        await SyncAsync();
        await SameAsync();
        Assert.Equal("refs/heads/yeniad", await _git.DoAsync(app.DataPath, "--git-dir", app.PathOf(_repo), "symbolic-ref", "HEAD"));
    }

    [Fact]
    public async Task An_empty_other_side_deletes_nothing()
    {
        await StartAsync("both");
        var before = await RefsAsync(_repo);
        foreach (var name in new[] { "refs/heads/main", "refs/heads/dev", "refs/tags/v1" })
        {
            await _theirs.DoAsync(_far, "--git-dir", app.PathOf(_there), "update-ref", "-d", name);
        }

        Assert.Contains("Karşıdaki repo artık boş", (await SyncAsync()).LastError);
        Assert.Equal(before, await RefsAsync(_repo));
        Assert.Empty(await RefsAsync(_there));
    }

    [Fact]
    public async Task A_public_repository_can_be_followed_without_a_token_but_not_changed()
    {
        Assert.Contains("token gerekli", await WebClient.TextAsync(await SetAsync("both", token: "")));
        Assert.Contains("token gerekli", await WebClient.TextAsync(await SetAsync("out", token: "")));
        Assert.Equal(HttpStatusCode.Redirect, (await SetAsync("in", token: "")).StatusCode);

        // This server has none that is public, so it says what is missing.
        Assert.Equal("Repo bulunamadı ya da bu token ile açılmıyor.", (await Eventually.GetAsync(MirrorAsync, m => m.LastError is not null)).LastError);
    }

    [Fact]
    public async Task The_direction_changes_without_typing_the_token_again_but_a_new_address_needs_it()
    {
        Assert.Matches("value=\"both\" checked", await (await _web.GetAsync(Settings)).Content.ReadAsStringAsync());
        await StartAsync("in");
        var page = await (await _web.GetAsync(Settings)).Content.ReadAsStringAsync();
        Assert.Matches("value=\"in\" checked", page);
        Assert.Contains("oradan buraya", page);
        Assert.DoesNotContain(app.TokenOf(_other.Username), page);
        Assert.Equal(HttpStatusCode.Redirect, (await SetAsync("both", token: "")).StatusCode);
        await _git.CommitAsync(_work, "y.txt", "y", "burada");
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main");
        await SameAsync();
        Assert.Contains("token gerekli", await WebClient.TextAsync(await SetAsync("both", token: "", address: $"{app.BaseAddress}{_other.Username}/baska.git")));
        Assert.Equal(FarUrl, (await MirrorAsync()).Url);
        Assert.Equal(HttpStatusCode.BadRequest, (await SetAsync("yok")).StatusCode);
    }

    [Fact]
    public async Task A_merge_there_ends_the_pull_request_here()
    {
        await StartAsync("both");
        await _git.DoAsync(_work, "switch", "-qc", "is");
        await _git.CommitAsync(_work, "is.txt", "1", "iş");
        await _git.DoAsync(_work, "push", "--quiet", "origin", "is");
        await SameAsync();
        await _web.PostAsync($"/{_user.Username}/proje/pulls/new?branch=is&into=main", "", ("title", "İş"));

        await _theirs.DoAsync(_far, "fetch", "--quiet", "origin");
        await _theirs.DoAsync(_far, "merge", "--quiet", "--no-ff", "-m", "Birleştir", "origin/is");
        await _theirs.DoAsync(_far, "push", "--quiet", "origin", "main");
        await SyncAsync();

        await Eventually.GetAsync(() => app.WithServiceAsync((AppDbContext db) => db.PullRequests.AsNoTracking().SingleAsync(p => p.RepositoryId == _repo.Id)), pull => pull.State == PullState.Merged);
    }

    [Fact]
    public async Task It_looks_by_itself_and_less_often_after_failures()
    {
        await StartAsync("in");
        await _theirs.CommitAsync(_far, "x.txt", "x", "orada");
        await _theirs.DoAsync(_far, "push", "--quiet", "origin", "main");
        Task LongAgo(TimeSpan span) => app.WithServiceAsync((AppDbContext db) => db.Mirrors.Where(m => m.RepositoryId == _repo.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.LastSyncAt, DateTimeOffset.UtcNow - span)));
        var timer = app.Services.GetServices<IHostedService>().OfType<MirrorTimer>().Single();

        // The timer also looks on its own, so what counts is that the repository was synced and not who asked for it.
        Task<Mirror> LooksAsync() => Eventually.GetAsync(
            async () =>
            {
                await timer.LookAsync();
                return await MirrorAsync();
            },
            mirror => mirror.LastSyncAt > DateTimeOffset.UtcNow.AddMinutes(-1));
        await LongAgo(TimeSpan.FromMinutes(1));
        Assert.DoesNotContain(_repo.Id, await timer.LookAsync());
        await LongAgo(TimeSpan.FromMinutes(6));
        await LooksAsync();
        await SameAsync();

        await app.WithServiceAsync((AppDbContext db) => db.Mirrors.Where(m => m.RepositoryId == _repo.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.Failures, 3)));
        await LongAgo(TimeSpan.FromMinutes(30));
        Assert.DoesNotContain(_repo.Id, await timer.LookAsync());
        await LongAgo(TimeSpan.FromMinutes(41));
        Assert.Equal(0, (await LooksAsync()).Failures);
    }

    [Fact]
    public async Task An_archived_repository_takes_nothing_in()
    {
        await StartAsync("both");
        var before = await RefsAsync(_repo);
        await _web.PostAsync(Settings, "Archive", ("value", "true"));
        await _theirs.CommitAsync(_far, "x.txt", "x", "orada");
        await _theirs.DoAsync(_far, "push", "--quiet", "origin", "main");
        Assert.Contains("arşiv", (await SyncAsync()).LastError);
        Assert.Equal(before, await RefsAsync(_repo));
    }

    [Theory]
    [InlineData("https://kurum@dev.azure.com/kurum/proje/_git/repo", "", "https://dev.azure.com/kurum/proje/_git/repo", "kurum")]
    [InlineData("https://kurum@dev.azure.com/kurum/proje/_git/repo", "ali", "https://dev.azure.com/kurum/proje/_git/repo", "ali")]
    [InlineData("https://github.com/ali/proje.git", "", "https://github.com/ali/proje.git", RemoteRepo.DefaultUsername)]
    [InlineData("https://ali:gizli@github.com/ali/proje.git", "", null, null)]
    [InlineData("https://ali:@github.com/ali/proje.git", "", null, null)]
    public void Addresses_as_the_platforms_show_them_are_accepted(string typed, string username, string? address, string? name)
    {
        var (repo, error) = RemoteRepo.Parse(typed, username, "t");
        Assert.Equal((address, name), (repo?.Address.AbsoluteUri, repo?.Username));
        Assert.Equal(address is null, error is not null);
    }
}
