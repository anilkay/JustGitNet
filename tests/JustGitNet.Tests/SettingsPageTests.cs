using System.Net;
using JustGitNet.Access;
using JustGitNet.Data;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Tests;

public class SettingsPageTests(AppFixture app) : IClassFixture<AppFixture>, IAsyncLifetime
{
    private readonly string _id = Guid.NewGuid().ToString("N")[..8];
    private User _owner = null!;
    private User _writer = null!;
    private Repository _repo = null!;
    private WebClient _ownerWeb = null!;
    private WebClient _adminWeb = null!;

    private string Page => $"/{_owner.Username}/proje/settings";

    public async Task InitializeAsync()
    {
        _owner = await app.AddUserAsync("s" + _id);
        _writer = await app.AddUserAsync("w" + _id);
        await app.AddUserAsync("y" + _id, admin: true);
        _repo = await app.AddRepoAsync(_owner, "proje");
        await app.GrantAsync(_repo, _writer, AccessLevel.Write);
        _ownerWeb = await WebClient.LoggedInAsync(app, _owner.Username);
        _adminWeb = await WebClient.LoggedInAsync(app, "y" + _id);
    }

    public Task DisposeAsync()
    {
        _ownerWeb.Dispose();
        _adminWeb.Dispose();
        return Task.CompletedTask;
    }

    private async Task Ok(WebClient web, string handler, params (string, string)[] form) =>
        Assert.StartsWith(Page, (await Post(web, handler, HttpStatusCode.Redirect, form)).Headers.Location!.OriginalString);

    private async Task<HttpResponseMessage> Post(WebClient web, string handler, HttpStatusCode expected, params (string, string)[] form)
    {
        var response = await web.PostAsync(Page, handler, form);
        Assert.Equal(expected, response.StatusCode);
        return response;
    }

    private Task<BranchRights> Rights(User user, string branch) => app.WithServiceAsync(async (AccessService a) =>
        await a.FindAsync(user, _owner.Username, "proje") is { } access ? (await a.BranchRightsAsync(user, access))(branch) : default);

    private Task<int> RuleId(string pattern) => app.WithServiceAsync((AppDbContext db) =>
        db.BranchRules.Where(r => r.RepositoryId == _repo.Id && r.Pattern == pattern).Select(r => r.Id).SingleAsync());

    [Fact]
    public async Task Only_the_owner_and_admins_see_the_page()
    {
        await app.AddUserAsync("x" + _id);
        using var writerWeb = await WebClient.LoggedInAsync(app, _writer.Username);
        using var strangerWeb = await WebClient.LoggedInAsync(app, "x" + _id);

        Assert.Equal(HttpStatusCode.OK, (await _ownerWeb.GetAsync(Page)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _adminWeb.GetAsync(Page)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await writerWeb.GetAsync(Page)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await strangerWeb.GetAsync(Page)).StatusCode);

        // The link to the page is shown to the same people.
        Assert.Contains($"href=\"{Page}\"", await _ownerWeb.GetTextAsync($"/{_owner.Username}/proje"));
        Assert.DoesNotContain($"href=\"{Page}\"", await writerWeb.GetTextAsync($"/{_owner.Username}/proje"));
    }

    [Fact]
    public async Task Posts_are_checked_like_the_page()
    {
        await app.AddUserAsync("x" + _id);
        using var writerWeb = await WebClient.LoggedInAsync(app, _writer.Username);
        using var strangerWeb = await WebClient.LoggedInAsync(app, "x" + _id);

        await Post(writerWeb, "AddRule", HttpStatusCode.Forbidden, ("pattern", "main"));
        await Post(writerWeb, "Delete", HttpStatusCode.Forbidden, ("confirmation", $"{_owner.Username}/proje"));
        await Post(strangerWeb, "AddRule", HttpStatusCode.NotFound, ("pattern", "main"));
        Assert.True((await Rights(_writer, "main")).CanPush);
    }

    [Fact]
    public async Task Owner_sees_force_but_only_an_admin_changes_it()
    {
        await app.AddRuleAsync(_repo, "main", (_writer, false));
        var rule = await RuleId("main");
        (string, string)[] force = [("userId", $"{_writer.Id}"), ("value", "true")];
        (string, string)[] ruleForce = [("ruleId", $"{rule}"), .. force];

        var ownerPage = await _ownerWeb.GetTextAsync(Page);
        Assert.DoesNotContain("handler=SetForce", ownerPage);
        Assert.DoesNotContain("handler=SetRuleForce", ownerPage);
        await Post(_ownerWeb, "SetForce", HttpStatusCode.Forbidden, force);
        await Post(_ownerWeb, "SetRuleForce", HttpStatusCode.Forbidden, ruleForce);
        Assert.DoesNotContain("force yetkili", await _ownerWeb.GetTextAsync(Page));

        await Ok(_adminWeb, "SetForce", force);
        Assert.True((await Rights(_writer, "dev")).CanForce);
        Assert.False((await Rights(_writer, "main")).CanForce);
        await Ok(_adminWeb, "SetRuleForce", ruleForce);
        Assert.True((await Rights(_writer, "main")).CanForce);
        Assert.Contains("force yetkili", await _ownerWeb.GetTextAsync(Page));
    }

    [Fact]
    public async Task Owner_manages_access()
    {
        var guest = await app.AddUserAsync("g" + _id);

        await Ok(_ownerWeb, "SetAccess", ("username", guest.Username), ("level", "Write"));
        Assert.True((await Rights(guest, "main")).CanPush);
        Assert.Contains(guest.Username, await _ownerWeb.GetTextAsync(Page));

        await Ok(_ownerWeb, "SetAccess", ("username", guest.Username), ("level", "Read"));
        Assert.False((await Rights(guest, "main")).CanPush);

        var unknown = await Post(_ownerWeb, "SetAccess", HttpStatusCode.OK, ("username", "hic-yok"), ("level", "Read"));
        Assert.Contains("Bu adda bir kullanıcı yok.", await WebClient.TextAsync(unknown));

        // A missing level must not be mistaken for taking the access away.
        await Post(_ownerWeb, "SetAccess", HttpStatusCode.BadRequest, ("username", guest.Username));
        Assert.Contains(guest.Username, await _ownerWeb.GetTextAsync(Page));

        await Ok(_ownerWeb, "RemoveAccess", ("username", guest.Username));
        Assert.DoesNotContain(guest.Username, await _ownerWeb.GetTextAsync(Page));
    }

    [Fact]
    public async Task Owner_manages_rules()
    {
        await Ok(_ownerWeb, "AddRule", ("pattern", "main"));
        Assert.False((await Rights(_writer, "main")).CanPush);
        Assert.Contains("Bu branch'lere yalnızca sahip ve yönetici push yapabilir.", await _ownerWeb.GetTextAsync(Page));
        var rule = ("ruleId", $"{await RuleId("main")}");
        var user = ("userId", $"{_writer.Id}");

        await Ok(_ownerWeb, "SetRuleUser", rule, user, ("listed", "true"));
        Assert.Equal(new BranchRights(CanPush: true, CanForce: false), await Rights(_writer, "main"));
        await Ok(_ownerWeb, "SetRuleUser", rule, user, ("listed", "false"));
        Assert.False((await Rights(_writer, "main")).CanPush);
        await Ok(_ownerWeb, "RemoveRule", rule);
        Assert.True((await Rights(_writer, "main")).CanPush);

        var invalid = await WebClient.TextAsync(await Post(_ownerWeb, "AddRule", HttpStatusCode.OK, ("pattern", "a..b")));
        Assert.Contains("Geçersiz branch adı.", invalid);
        Assert.Contains("value=\"a..b\"", invalid);
    }

    [Fact]
    public async Task Rule_for_a_missing_branch_says_so_until_it_exists()
    {
        await Ok(_ownerWeb, "AddRule", ("pattern", "release/*"));
        Assert.DoesNotContain("branch henüz yok", await _ownerWeb.GetTextAsync(Page));
        await Ok(_ownerWeb, "AddRule", ("pattern", "main"));
        Assert.Contains("branch henüz yok", await _ownerWeb.GetTextAsync(Page));

        using var git = new GitClient(app.BaseAddress, _owner.Username, app.TokenOf(_owner.Username));
        var work = await git.CloneAsync(_owner.Username, "proje");
        await git.CommitAsync(work, "a.txt", "a", "ilk");
        await git.DoAsync(work, "push", "--quiet", "origin", "main");

        Assert.DoesNotContain("branch henüz yok", await _ownerWeb.GetTextAsync(Page));
    }

    [Fact]
    public async Task Only_people_with_write_access_are_offered_for_a_rule()
    {
        var reader = await app.AddUserAsync("r" + _id);
        await app.GrantAsync(_repo, reader, AccessLevel.Read);
        await app.AddRuleAsync(_repo, "main");

        var html = await _ownerWeb.GetTextAsync(Page);

        Assert.Contains($"<option value=\"{_writer.Id}\">", html);
        Assert.DoesNotContain($"<option value=\"{reader.Id}\">", html);
    }

    [Fact]
    public async Task Deleting_needs_the_full_name()
    {
        var refused = await Post(_ownerWeb, "Delete", HttpStatusCode.OK, ("confirmation", "proje"));
        Assert.Contains($"Silmek için {_owner.Username}/proje yazın.", await WebClient.TextAsync(refused));
        Assert.Equal(HttpStatusCode.OK, (await _ownerWeb.GetAsync(Page)).StatusCode);

        var deleted = await Post(_ownerWeb, "Delete", HttpStatusCode.Redirect, ("confirmation", $"{_owner.Username}/proje"));

        Assert.Equal("/", deleted.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.NotFound, (await _ownerWeb.GetAsync($"/{_owner.Username}/proje")).StatusCode);
    }
}
