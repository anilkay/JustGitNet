using System.Net;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Outside;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

/// <summary>The other server is this application itself, with a repository of someone else.</summary>
public class MirrorTests(OutsideFixture app) : IClassFixture<OutsideFixture>, IAsyncLifetime
{
    private User _user = null!;
    private User _other = null!;
    private Repository _repo = null!;
    private Repository _target = null!;
    private GitClient _git = null!;
    private WebClient _web = null!;
    private string _work = "";

    private string Settings => $"/{_user.Username}/proje/settings";

    private string TargetUrl => $"{app.BaseAddress}{_other.Username}/ayna.git";

    public async Task InitializeAsync()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        _user = await app.AddUserAsync("m" + id);
        _other = await app.AddUserAsync("t" + id);
        _repo = await app.AddRepoAsync(_user, "proje");
        _target = await app.AddRepoAsync(_other, "ayna");
        _git = new GitClient(app.BaseAddress, _user.Username, app.TokenOf(_user.Username));
        _web = await WebClient.LoggedInAsync(app, _user.Username);
        _work = await _git.CloneAsync(_user.Username, "proje");
        await _git.CommitAsync(_work, "a.txt", "1", "ilk");
        await _git.DoAsync(_work, "tag", "-a", "v1", "-m", "sürüm");
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main", "main:dev", "v1");
    }

    public Task DisposeAsync()
    {
        _git.Dispose();
        _web.Dispose();
        return Task.CompletedTask;
    }

    private Task<HttpResponseMessage> SetAsync(string? url = null, string? token = null) =>
        _web.PostAsync(Settings, "SetMirror", ("address", url ?? TargetUrl), ("username", _other.Username), ("token", token ?? app.TokenOf(_other.Username)), ("direction", "out"));

    private Task<Mirror> MirrorAsync() => app.WithServiceAsync((AppDbContext db) => db.Mirrors.AsNoTracking().SingleAsync(m => m.RepositoryId == _repo.Id));

    /// <summary>What a repository has, without what the server keeps for itself.</summary>
    private Task<string> RefsAsync(Repository repo) =>
        _git.DoAsync(_work, "--git-dir", app.PathOf(repo), "for-each-ref", "--format=%(objectname) %(refname)", "refs/heads", "refs/tags");

    private async Task SameAsync()
    {
        await Eventually.GetAsync(async () => (await RefsAsync(_repo), await RefsAsync(_target)), both => both.Item1 == both.Item2);
        await Eventually.GetAsync(MirrorAsync, mirror => mirror is { IsPending: false, LastError: null, LastSyncAt: not null });
    }

    private async Task<string> ErrorAsync() => (await Eventually.GetAsync(MirrorAsync, mirror => mirror.LastError is not null)).LastError!;

    [Fact]
    public async Task Other_side_follows_every_change()
    {
        Assert.Equal(HttpStatusCode.Redirect, (await SetAsync()).StatusCode);
        await SameAsync();
        Assert.DoesNotContain(app.TokenOf(_other.Username), await _web.GetTextAsync(Settings));
        Assert.NotEqual(app.TokenOf(_other.Username), (await MirrorAsync()).ProtectedToken);

        // New, rewritten, moved and deleted. In place of "dev" comes "dev/ş", for which the first has to be gone.
        await _git.CommitAsync(_work, "ş.txt", "2", "ikinci");
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main");
        await SameAsync();
        await _git.DoAsync(_work, "commit", "--amend", "--quiet", "-m", "başka");
        await _git.DoAsync(_work, "tag", "-f", "v1");
        await _git.DoAsync(_work, "push", "--quiet", "--force", "origin", "main", "v1", ":dev");
        await SameAsync();
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main:refs/heads/dev/ş");
        await SameAsync();
        Assert.Contains("refs/heads/dev/ş", await RefsAsync(_target));

        // So does an undo on the page.
        var id = await app.WithServiceAsync((AppDbContext db) => db.PushedRefs
            .Where(r => r.Push.RepositoryId == _repo.Id && r.Change == RefChange.Rewritten && r.RefName == "refs/heads/main").Select(r => r.Id).SingleAsync());
        await _web.PostAsync($"/{_user.Username}/proje/pushes", "Undo", ("id", $"{id}"));
        await SameAsync();
        await app.AssertIntactAsync(_repo);
        Assert.DoesNotContain("justgitnet", await _git.DoAsync(_work, "ls-remote", "origin"));
    }

    [Fact]
    public async Task Work_of_others_on_the_other_side_is_never_overwritten()
    {
        await SetAsync();
        await SameAsync();
        using var theirs = new GitClient(app.BaseAddress, _other.Username, app.TokenOf(_other.Username));
        var folder = await theirs.CloneAsync(_other.Username, "ayna");
        await theirs.CommitAsync(folder, "x.txt", "x", "onların");
        await theirs.DoAsync(folder, "push", "--quiet", "origin", "main", "main:kendi");
        var before = await theirs.DoAsync(folder, "rev-parse", "HEAD");

        await _git.CommitAsync(_work, "b.txt", "2", "bizim");
        await _git.DoAsync(_work, "push", "--quiet", "--force", "origin", "main", "main:dev");

        Assert.Equal("main: hedefte başkası değiştirmiş, üzerine yazılmadı", await ErrorAsync());
        var refs = await RefsAsync(_target);
        Assert.Contains($"{before} refs/heads/main", refs);
        Assert.Contains($"{before} refs/heads/kendi", refs);
        Assert.Contains($"{await _git.DoAsync(_work, "rev-parse", "HEAD")} refs/heads/dev", refs);
        Assert.Contains("hedefte başkası değiştirmiş", await _web.GetTextAsync(Settings));
    }

    [Fact]
    public async Task Sync_button_notices_what_others_have_changed_there()
    {
        await SetAsync();
        await SameAsync();
        await _git.DoAsync(_work, "--git-dir", app.PathOf(_target), "update-ref", "-d", "refs/heads/dev");

        await _web.PostAsync(Settings, "SyncMirror");

        Assert.Equal("dev: hedefte başkası değiştirmiş, üzerine yazılmadı", await ErrorAsync());
    }

    [Fact]
    public async Task Target_with_a_history_of_its_own_keeps_it()
    {
        using var theirs = new GitClient(app.BaseAddress, _other.Username, app.TokenOf(_other.Username));
        var folder = await theirs.CloneAsync(_other.Username, "ayna");
        await theirs.CommitAsync(folder, "x.txt", "x", "başka proje");
        await theirs.DoAsync(folder, "push", "--quiet", "origin", "main");

        await SetAsync();

        Assert.Equal("main: hedefte burada olmayan commit'ler var, üzerine yazılmadı", await ErrorAsync());
        Assert.Contains($"{await theirs.DoAsync(folder, "rev-parse", "HEAD")} refs/heads/main", await RefsAsync(_target));
    }

    [Fact]
    public async Task Target_that_is_behind_catches_up()
    {
        await _git.DoAsync(_work, "push", "--quiet", TargetUrl.Replace("://", $"://{_other.Username}:{app.TokenOf(_other.Username)}@"), "main");
        await _git.CommitAsync(_work, "b.txt", "2", "ikinci");
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main");

        await SetAsync();

        await SameAsync();
    }

    [Fact]
    public async Task Wrong_token_is_explained_and_a_new_one_helps()
    {
        await SetAsync(token: "yanlis");
        Assert.Equal("Repo bulunamadı ya da bu token ile açılmıyor.", await ErrorAsync());
        Assert.True((await MirrorAsync()).IsPending);

        await SetAsync();
        await SameAsync();

        // Rewritten while the token was no good.
        await SetAsync(token: "yanlis");
        await ErrorAsync();
        await _git.DoAsync(_work, "commit", "--amend", "--quiet", "-m", "başka");
        await _git.DoAsync(_work, "push", "--quiet", "--force", "origin", "main");
        await SetAsync();
        await SameAsync();
    }

    [Fact]
    public async Task Interrupted_mirror_goes_on_after_a_restart()
    {
        await SetAsync();
        await SameAsync();
        await _git.DoAsync(_work, "--git-dir", app.PathOf(_repo), "update-ref", "refs/heads/sessiz", "refs/heads/main");
        await app.WithServiceAsync((AppDbContext db) => db.Mirrors.Where(m => m.RepositoryId == _repo.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.IsPending, true)));

        await new OutsideStart(app.Services.GetRequiredService<IServiceScopeFactory>(), app.Services.GetRequiredService<JobQueue>()).StartAsync(CancellationToken.None);

        await SameAsync();
    }

    [Fact]
    public async Task Removed_mirror_hears_nothing_more_and_leaves_nothing()
    {
        await SetAsync();
        await SameAsync();
        var before = await RefsAsync(_target);

        Assert.Equal(HttpStatusCode.Redirect, (await _web.PostAsync(Settings, "RemoveMirror")).StatusCode);
        await _git.CommitAsync(_work, "b.txt", "2", "ikinci");
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main");
        await Task.Delay(500);

        Assert.Equal(before, await RefsAsync(_target));
        Assert.Empty(await _git.DoAsync(_work, "--git-dir", app.PathOf(_repo), "for-each-ref", "refs/justgitnet/mirror"));
        Assert.False(await app.WithServiceAsync((AppDbContext db) => db.Mirrors.AnyAsync(m => m.RepositoryId == _repo.Id)));
    }

    [Fact]
    public async Task Only_owner_and_admin_set_it_up_and_only_with_a_token()
    {
        await app.GrantAsync(_repo, _other, AccessLevel.Write);
        using var web = await WebClient.LoggedInAsync(app, _other.Username);
        foreach (var handler in new[] { "SetMirror", "RemoveMirror", "SyncMirror" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await web.PostAsync(Settings, handler, ("address", TargetUrl), ("token", "x"))).StatusCode);
        }

        Assert.Contains("token gerekli", await WebClient.TextAsync(await SetAsync(token: " ")));
        Assert.False(await app.WithServiceAsync((AppDbContext db) => db.Mirrors.AnyAsync(m => m.RepositoryId == _repo.Id)));
    }

    [Fact]
    public async Task Many_refs_go_over_in_several_commands()
    {
        var head = await _git.DoAsync(_work, "rev-parse", "HEAD");
        await _git.RunWithInputAsync(_work, string.Concat(Enumerable.Range(0, 230).Select(i => $"create refs/tags/s{i} {head}\n")), "--git-dir", app.PathOf(_repo), "update-ref", "--stdin");

        await SetAsync();

        await SameAsync();
        Assert.Equal(233, (await RefsAsync(_target)).Split('\n').Length);
    }
}
