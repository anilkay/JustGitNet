using System.Net;
using System.Net.Http.Headers;
using System.Text;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Outside;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

/// <summary>The other server is this application itself, with a repository of someone else.</summary>
public class ImportTests(OutsideFixture app) : IClassFixture<OutsideFixture>, IAsyncLifetime
{
    private User _other = null!;
    private User _user = null!;
    private GitClient _source = null!;
    private WebClient _web = null!;
    private string _work = "";

    private string SourceUrl => $"{app.BaseAddress}{_other.Username}/kaynak.git";

    public async Task InitializeAsync()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        _other = await app.AddUserAsync("o" + id);
        _user = await app.AddUserAsync("i" + id);
        await app.AddRepoAsync(_other, "kaynak");
        _source = new GitClient(app.BaseAddress, _other.Username, app.TokenOf(_other.Username));
        _web = await WebClient.LoggedInAsync(app, _user.Username);
        _work = await _source.CloneAsync(_other.Username, "kaynak");
        await _source.CommitAsync(_work, "a.txt", "1", "ilk");
        await _source.DoAsync(_work, "tag", "-a", "v1", "-m", "sürüm");
        await _source.DoAsync(_work, "push", "--quiet", "origin", "main:gelistirme", "main:main", "v1");
    }

    public Task DisposeAsync()
    {
        _source.Dispose();
        _web.Dispose();
        return Task.CompletedTask;
    }

    private Task<HttpResponseMessage> CreateAsync(string address, string name = "kopya", string token = "", string username = "") =>
        _web.PostAsync("/repos/new", "", ("Name", name), ("address", address), ("username", username), ("token", token));

    private Task<RepoImport?> ImportAsync(string name = "kopya") => app.WithServiceAsync(async (AppDbContext db) =>
        await db.RepoImports.AsNoTracking().SingleOrDefaultAsync(i => db.Repositories.Any(r => r.Id == i.RepositoryId && r.OwnerId == _user.Id && r.Name == name)));

    private async Task<string> ErrorAsync() => (await Eventually.GetAsync(() => ImportAsync(), import => import is { Error: not null }))!.Error!;

    private Task DoneAsync() => Eventually.GetAsync(() => ImportAsync(), import => import is null or { Error: not null });

    [Fact]
    public async Task Branches_tags_and_default_branch_come_along()
    {
        // Its default branch is neither the first nor called main.
        var sourcePath = app.PathOf(await app.WithServiceAsync((AppDbContext db) => db.Repositories.SingleAsync(r => r.OwnerId == _other.Id)));
        await _source.DoAsync(_work, "--git-dir", sourcePath, "symbolic-ref", "HEAD", "refs/heads/gelistirme");

        var response = await CreateAsync(SourceUrl, token: app.TokenOf(_other.Username), username: _other.Username);

        Assert.Equal($"/{_user.Username}/kopya", response.Headers.Location!.OriginalString);
        await DoneAsync();
        Assert.Null(await ImportAsync());
        using var git = new GitClient(app.BaseAddress, _user.Username, app.TokenOf(_user.Username));
        var clone = await git.CloneAsync(_user.Username, "kopya");
        Assert.Equal("gelistirme", await git.DoAsync(clone, "branch", "--show-current"));
        Assert.Equal(
            await _source.DoAsync(_work, "ls-remote", "origin", "refs/heads/*", "refs/tags/*"),
            await git.DoAsync(clone, "ls-remote", "origin", "refs/heads/*", "refs/tags/*"));
        Assert.Contains("ilk", await _web.GetTextAsync($"/{_user.Username}/kopya"));
        await git.CommitAsync(clone, "b.txt", "2", "devam");
        await git.DoAsync(clone, "push", "--quiet", "origin", "gelistirme");
    }

    [Fact]
    public async Task Failure_is_explained_and_can_be_repeated_on_the_page()
    {
        await CreateAsync(SourceUrl, token: "yanlis-token");

        Assert.Equal("Repo bulunamadı ya da bu token ile açılmıyor.", await ErrorAsync());
        var page = $"/{_user.Username}/kopya";
        var html = await _web.GetTextAsync(page);
        Assert.Contains("İçe aktarılamadı: Repo bulunamadı", html);
        Assert.Contains($"value=\"{SourceUrl}\"", html);
        Assert.DoesNotContain("yanlis-token", html);

        var again = await _web.PostAsync(page, "Import", ("address", SourceUrl), ("username", _other.Username), ("token", app.TokenOf(_other.Username)));
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        await DoneAsync();
        Assert.Contains("ilk", await _web.GetTextAsync(page));

        // Not over what is there now.
        await _web.PostAsync(page, "Import", ("address", SourceUrl));
        Assert.Null(await ImportAsync());
    }

    [Fact]
    public async Task Empty_source_is_an_error()
    {
        await app.AddRepoAsync(_other, "bos");
        await CreateAsync($"{app.BaseAddress}{_other.Username}/bos.git", token: app.TokenOf(_other.Username), username: _other.Username);
        Assert.Equal("Karşıdaki repo boş.", await ErrorAsync());
    }

    [Theory]
    [InlineData("ssh://git@example.com/a/b.git")]
    [InlineData("git@example.com:a/b.git")]
    [InlineData("file:///etc")]
    [InlineData("ext::sh -c touch% /tmp/x")]
    [InlineData("--upload-pack=touch")]
    [InlineData("https://ali:parola@example.com/a.git")]
    public async Task Address_that_is_no_web_address_makes_no_repository(string address)
    {
        var html = await WebClient.TextAsync(await CreateAsync(address, "kotu"));

        Assert.Contains("class=\"message error\"", html);
        Assert.False(await app.WithServiceAsync((AppDbContext db) => db.Repositories.AnyAsync(r => r.OwnerId == _user.Id)));
    }

    [Fact]
    public async Task Source_cannot_lead_on_to_another_place()
    {
        await using var trap = await Receiver.StartAsync();
        await using var redirector = await Receiver.StartAsync();
        redirector.Answer = (_, context) =>
        {
            context.Response.StatusCode = 302;
            context.Response.Headers.Location = trap.Url + "/a.git/info/refs?service=git-upload-pack";
            return Task.CompletedTask;
        };

        await CreateAsync(redirector.Url + "/a.git", token: "gizli");

        Assert.Equal("Adres başka yere yönlendiriyor. Tarayıcıda açıp son adresi yazın.", await ErrorAsync());
        Assert.Empty(trap.Messages);
        var asked = await redirector.NextAsync();
        Assert.Equal(new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("oauth2:gizli"))).ToString(), asked.Headers.Authorization);
    }

    [Fact]
    public async Task While_it_runs_the_page_says_so_pushes_wait_and_deleting_ends_it()
    {
        await using var slow = await Receiver.StartAsync();
        var release = new TaskCompletionSource();
        slow.Answer = async (_, context) =>
        {
            await release.Task;
            context.Response.StatusCode = 500;
        };
        await CreateAsync(slow.Url + "/a.git");
        using var git = new GitClient(app.BaseAddress, _user.Username, app.TokenOf(_user.Username));

        var page = await _web.GetTextAsync($"/{_user.Username}/kopya");
        var push = await _source.RunAsync(_work, "push", git.UrlOf(_user.Username, "kopya"), "main");
        var second = await _web.PostAsync($"/{_user.Username}/kopya", "Import", ("address", SourceUrl));

        Assert.Contains("İçe aktarılıyor", page);
        Assert.Contains("http-equiv=\"refresh\"", page);
        Assert.NotEqual(0, push.ExitCode);
        Assert.Contains("içe aktarılıyor", push.Error);
        Assert.Contains("İçe aktarılıyor", await WebClient.TextAsync(second));

        var repo = await app.WithServiceAsync((AppDbContext db) => db.Repositories.Include(r => r.Owner).SingleAsync(r => r.OwnerId == _user.Id));
        await _web.PostAsync($"/{_user.Username}/kopya/settings", "Delete", ("confirmation", $"{_user.Username}/kopya"));
        release.SetResult();
        Assert.Null(await ImportAsync());
        Assert.False(Directory.Exists(app.PathOf(repo)));
    }

    [Fact]
    public async Task One_user_runs_only_so_many_at_once()
    {
        await using var slow = await Receiver.StartAsync();
        slow.Answer = (_, context) => Task.Delay(Timeout.Infinite, context.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        for (var i = 1; i <= ImportService.MaxPerUser; i++)
        {
            Assert.Equal(HttpStatusCode.Redirect, (await CreateAsync(slow.Url + "/a.git", $"kopya{i}")).StatusCode);
        }

        Assert.Contains($"Aynı anda en fazla {ImportService.MaxPerUser}", await WebClient.TextAsync(await CreateAsync(slow.Url + "/a.git", "fazla")));
        Assert.False(await app.WithServiceAsync((AppDbContext db) => db.Repositories.AnyAsync(r => r.OwnerId == _user.Id && r.Name == "fazla")));

        await app.AddRepoAsync(_user, "bos");
        var second = await _web.PostAsync($"/{_user.Username}/bos", "Import", ("address", slow.Url + "/a.git"));
        Assert.Contains("Aynı anda en fazla", await WebClient.TextAsync(second));
    }

    [Fact]
    public async Task A_server_that_never_ends_is_left()
    {
        // A byte now and then is enough for git to go on waiting.
        await using var slow = await Receiver.StartAsync();
        slow.Answer = async (_, context) =>
        {
            context.Response.ContentType = "application/x-git-upload-pack-advertisement";
            while (!context.RequestAborted.IsCancellationRequested)
            {
                await context.Response.WriteAsync(new string(' ', 1000));
                await context.Response.Body.FlushAsync();
                await Task.Delay(100);
            }
        };
        var git = new RemoteGit(app.Services.GetRequiredService<GitRunner>(), app.Services.GetRequiredService<OutsideGuard>()) { TimeLimit = TimeSpan.FromSeconds(2) };
        var result = await git.RunAsync(new RemoteRepo(new Uri(slow.Url + "/a.git"), "x", null), ["ls-remote", null]).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.NotEqual(0, result.ExitCode);
        Assert.Equal("Karşı sunucu çok yavaş, bu yüzden bırakıldı.", RemoteGit.Explain(result.Error));
    }

    [Fact]
    public async Task Of_many_attempts_at_the_same_moment_only_so_many_begin()
    {
        await using var slow = await Receiver.StartAsync();
        slow.Answer = (_, context) => Task.Delay(Timeout.Infinite, context.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        var repos = new List<Repository>();
        for (var i = 0; i < 6; i++)
        {
            repos.Add(await app.AddRepoAsync(_user, $"yaris{i}"));
        }

        async Task<int> StartAsync(IEnumerable<int> ids) => (await Task.WhenAll(ids.Select(id => Task.Run(() =>
            app.WithServiceAsync((ImportService imports) => imports.StartAsync(_user, id, slow.Url + "/a.git", null, null)))))).Count(result => result.Status == OpStatus.Ok);

        Assert.Equal(1, await StartAsync(Enumerable.Repeat(repos[0].Id, 6)));
        Assert.Equal(ImportService.MaxPerUser - 1, await StartAsync(repos.Skip(1).Select(repo => repo.Id)));
    }

    [Fact]
    public async Task What_cannot_begin_any_more_does_not_look_as_if_it_ran()
    {
        await using var small = new SmallServer();
        await small.App.InitializeAsync();
        var user = await small.App.AddUserAsync("ali");
        await small.App.Services.GetRequiredService<JobQueue>().StopAsync(CancellationToken.None);

        await small.App.WithServiceAsync((ImportService imports) => imports.CreateAsync(user, "kopya", SourceUrl, null, null));

        Assert.Contains("Yeniden deneyin", (await small.App.WithServiceAsync((AppDbContext db) => db.RepoImports.AsNoTracking().SingleAsync())).Error);
    }

    [Fact]
    public async Task Only_the_owner_imports_into_a_repository()
    {
        var repo = await app.AddRepoAsync(_other, "hedef");
        await app.GrantAsync(repo, _user, AccessLevel.Write);

        var response = await _web.PostAsync($"/{_other.Username}/hedef", "Import", ("address", SourceUrl));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain("İçe aktar", await _web.GetTextAsync($"/{_other.Username}/hedef"));
    }

    [Fact]
    public async Task Restart_ends_what_was_running()
    {
        var repo = await app.AddRepoAsync(_user, "yarim");
        await app.WithServiceAsync((AppDbContext db) =>
        {
            db.Add(new RepoImport { RepositoryId = repo.Id, Url = SourceUrl, StartedAt = DateTimeOffset.UtcNow });
            return db.SaveChangesAsync();
        });

        await new OutsideStart(app.Services.GetRequiredService<IServiceScopeFactory>(), app.Services.GetRequiredService<JobQueue>()).StartAsync(CancellationToken.None);

        Assert.Contains("yeniden başladı", (await ImportAsync("yarim"))!.Error);
    }

    [Fact]
    public async Task Source_that_is_too_big_is_given_up()
    {
        // It passes on the list of branches and then keeps git waiting.
        await using var slow = await Receiver.StartAsync();
        using var http = new HttpClient { BaseAddress = app.BaseAddress };
        var never = new TaskCompletionSource();
        slow.Answer = async (_, context) =>
        {
            if (HttpMethods.IsPost(context.Request.Method) && !context.Request.Headers["Git-Protocol"].ToString().Contains('2'))
            {
                await never.Task.WaitAsync(context.RequestAborted);
            }

            using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), context.Request.Path + context.Request.QueryString);
            request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
            using var response = await http.SendAsync(request, context.RequestAborted);
            context.Response.ContentType = response.Content.Headers.ContentType!.ToString();
            await response.Content.CopyToAsync(context.Response.Body);
        };
        await using var small = new SmallServer();
        await small.App.InitializeAsync();
        var user = await small.App.AddUserAsync("ali");

        await small.App.WithServiceAsync((ImportService imports) => imports.CreateAsync(
            user, "kopya", $"{slow.Url}/{_other.Username}/kaynak.git", _other.Username, app.TokenOf(_other.Username)));

        var import = await Eventually.GetAsync(
            () => small.App.WithServiceAsync((AppDbContext db) => db.RepoImports.AsNoTracking().SingleAsync()), import => import.Error is not null);
        Assert.Contains("MaxPushBytes", import.Error);
    }

    private sealed class SmallServer : IAsyncDisposable
    {
        public AppFixture App { get; } = new AppFixture()
            .With("JustGitNet:AllowedPrivateNetworks:0", "127.0.0.0/8").With("JustGitNet:MaxPushBytes", "-1");

        public async ValueTask DisposeAsync() => await App.DisposeAsync();
    }
}
