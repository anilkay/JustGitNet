using System.Net;
using JustGitNet.Data;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Tests;

/// <summary>Name, description and archive of a repository.</summary>
public class RepoCardTests(AppFixture app) : IClassFixture<AppFixture>, IAsyncLifetime
{
    private User _user = null!;
    private User _writer = null!;
    private Repository _repo = null!;
    private WebClient _web = null!;
    private GitClient _git = null!;
    private string _work = "";

    private string Settings => $"/{_user.Username}/proje/settings";

    public async Task InitializeAsync()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        _user = await app.AddUserAsync("k" + id);
        _writer = await app.AddUserAsync("w" + id);
        _repo = await app.AddRepoAsync(_user, "proje");
        await app.GrantAsync(_repo, _writer, AccessLevel.Write);
        _web = await WebClient.LoggedInAsync(app, _user.Username);
        _git = new GitClient(app.BaseAddress, _user.Username, app.TokenOf(_user.Username));
        _work = await _git.CloneAsync(_user.Username, "proje");
        await _git.CommitAsync(_work, "a.txt", "1", "ilk");
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main");
    }

    public Task DisposeAsync()
    {
        _web.Dispose();
        _git.Dispose();
        return Task.CompletedTask;
    }

    private Task<HttpResponseMessage> DescribeAsync(string name, string description) =>
        _web.PostAsync(Settings, "Describe", ("name", name), ("description", description));

    [Fact]
    public async Task Description_is_shown_and_cannot_carry_html()
    {
        Assert.Equal(HttpStatusCode.Redirect, (await DescribeAsync("proje", "  Vapur <b>saatleri</b> ")).StatusCode);

        foreach (var page in new[] { "/", $"/{_user.Username}/proje" })
        {
            var html = await (await _web.GetAsync(page)).Content.ReadAsStringAsync();
            Assert.Contains("Vapur &lt;b&gt;saatleri&lt;/b&gt;", html);
        }

        Assert.Contains("en fazla 200", await WebClient.TextAsync(await DescribeAsync("proje", new string('x', 201))));
        Assert.Contains("tek satır", await WebClient.TextAsync(await DescribeAsync("proje", "a\nb")));
    }

    [Fact]
    public async Task New_name_moves_the_address_and_keeps_everything_else()
    {
        var response = await DescribeAsync("vapur", "");

        Assert.Equal($"/{_user.Username}/vapur/settings#general", response.Headers.Location!.OriginalString);
        Assert.Contains("ilk", await _web.GetTextAsync($"/{_user.Username}/vapur"));
        Assert.Equal(HttpStatusCode.NotFound, (await _web.GetAsync($"/{_user.Username}/proje")).StatusCode);
        Assert.NotEqual(0, (await _git.RunAsync(_work, "fetch", "origin")).ExitCode);
        await _git.DoAsync(_work, "remote", "set-url", "origin", _git.UrlOf(_user.Username, "vapur"));
        await _git.CommitAsync(_work, "b.txt", "2", "ikinci");
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main");
        Assert.True(await app.WithServiceAsync((AppDbContext db) => db.RepositoryAccess.AnyAsync(a => a.RepositoryId == _repo.Id && a.UserId == _writer.Id)));
    }

    [Fact]
    public async Task Name_must_be_valid_and_free_but_its_case_may_change()
    {
        await app.AddRepoAsync(_user, "dolu");

        Assert.Contains("bu adda başka", await WebClient.TextAsync(await DescribeAsync("DOLU", "")));
        Assert.Contains("Repo adı 1-100", await WebClient.TextAsync(await DescribeAsync("../x", "")));
        Assert.Equal(HttpStatusCode.Redirect, (await DescribeAsync("Proje", "")).StatusCode);
    }

    [Fact]
    public async Task Archived_repository_is_read_but_not_changed()
    {
        // Something that could be undone.
        await _git.DoAsync(_work, "commit", "--amend", "--quiet", "-m", "başka");
        await _git.DoAsync(_work, "push", "--quiet", "--force", "origin", "main");
        await _git.DoAsync(_work, "tag", "v1");
        var id = await app.WithServiceAsync((AppDbContext db) => db.PushedRefs
            .Where(r => r.Push.RepositoryId == _repo.Id && r.Change == RefChange.Rewritten).Select(r => r.Id).SingleAsync());
        var pushes = $"/{_user.Username}/proje/pushes";
        Assert.Contains("Geri al", await _web.GetTextAsync(pushes));

        await _web.PostAsync(Settings, "Archive", ("value", "true"));

        foreach (var name in new[] { "main", "main:yeni", "v1" })
        {
            var push = await _git.RunAsync(_work, "push", "origin", name);
            Assert.NotEqual(0, push.ExitCode);
            Assert.Contains("arşivlendi", push.Error);
        }

        Assert.DoesNotContain("Geri al", await _web.GetTextAsync(pushes));
        Assert.Equal(HttpStatusCode.Forbidden, (await _web.PostAsync(pushes, "Undo", ("id", $"{id}"))).StatusCode);
        await _git.CloneAsync(_user.Username, "proje");
        Assert.Contains(">arşiv<", await _web.GetTextAsync("/"));

        await _web.PostAsync(Settings, "Archive", ("value", "false"));
        await _git.DoAsync(_work, "push", "--quiet", "origin", "v1");
    }

    [Fact]
    public async Task Only_owner_and_admin_change_any_of_it()
    {
        using var web = await WebClient.LoggedInAsync(app, _writer.Username);

        Assert.Equal(HttpStatusCode.Forbidden, (await web.PostAsync(Settings, "Describe", ("name", "x"), ("description", ""))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await web.PostAsync(Settings, "Archive", ("value", "true"))).StatusCode);
    }

    [Fact]
    public async Task New_repository_can_begin_with_a_description()
    {
        await _web.PostAsync("/repos/new", "", ("Name", "yeni"), ("description", "Deneme alanı"));

        Assert.Contains("Deneme alanı", await _web.GetTextAsync($"/{_user.Username}/yeni"));
    }
}
