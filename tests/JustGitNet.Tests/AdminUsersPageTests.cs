using System.Net;
using JustGitNet.Data;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Tests;

public class AdminUsersPageTests(AppFixture app) : IClassFixture<AppFixture>
{
    private const string Page = "/admin/users";
    private const string Password = "parola-12345";

    private async Task<WebClient> AdminAsync()
    {
        if (!await app.WithServiceAsync((AppDbContext db) => db.Users.AnyAsync(u => u.Username == "yonetici")))
        {
            await app.AddUserAsync("yonetici", admin: true);
        }

        return await WebClient.LoggedInAsync(app, "yonetici");
    }

    private static async Task Ok(Task<HttpResponseMessage> post) =>
        Assert.Equal(Page, (await post).Headers.Location?.OriginalString);

    private async Task<HttpStatusCode> LoginStatus(string name, string password)
    {
        using var browser = new WebClient(app.BaseAddress);
        return (await browser.TryLoginAsync(name, password)).StatusCode;
    }

    [Fact]
    public async Task Others_are_kept_out()
    {
        var user = await app.AddUserAsync("siradan");
        using var browser = await WebClient.LoggedInAsync(app, "siradan");

        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(Page)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync(Page, "SetAdmin", ("userId", $"{user.Id}"), ("value", "true"))).StatusCode);
        Assert.False((await app.ReloadAsync(user)).IsAdmin);
        Assert.DoesNotContain(Page, await browser.GetTextAsync("/"));
    }

    [Fact]
    public async Task Created_user_can_log_in()
    {
        using var admin = await AdminAsync();
        Assert.Contains(Page, await admin.GetTextAsync("/"));

        await Ok(admin.PostAsync(Page, "Create", ("username", "yeni"), ("password", Password)));

        Assert.Contains("yeni", await admin.GetTextAsync(Page));
        Assert.Equal(HttpStatusCode.Redirect, await LoginStatus("yeni", Password));
        var user = await app.WithServiceAsync((AppDbContext db) => db.Users.SingleAsync(u => u.Username == "yeni"));
        Assert.False(user.IsAdmin);

        var again = await WebClient.TextAsync(await admin.PostAsync(Page, "Create", ("username", "yeni"), ("password", Password), ("isAdmin", "true")));
        Assert.Contains("Bu kullanıcı adı kullanılıyor.", again);
        Assert.DoesNotContain(Password, again);
    }

    [Fact]
    public async Task Password_role_and_state_can_be_changed()
    {
        using var admin = await AdminAsync();
        var user = await app.AddUserAsync("degisken");
        var id = ("userId", $"{user.Id}");

        await Ok(admin.PostAsync(Page, "ResetPassword", id, ("password", "yeni-parola-1")));
        Assert.Equal(HttpStatusCode.Redirect, await LoginStatus("degisken", "yeni-parola-1"));

        await Ok(admin.PostAsync(Page, "SetAdmin", id, ("value", "true")));
        Assert.True((await app.ReloadAsync(user)).IsAdmin);
        await Ok(admin.PostAsync(Page, "SetAdmin", id, ("value", "false")));

        await Ok(admin.PostAsync(Page, "SetActive", id, ("value", "false")));
        Assert.Equal(HttpStatusCode.OK, await LoginStatus("degisken", "yeni-parola-1"));
        Assert.Contains("devre dışı", await admin.GetTextAsync(Page));

        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync(Page, "SetActive", ("userId", "999999"), ("value", "true"))).StatusCode);
    }

    [Fact]
    public async Task A_missing_value_changes_nothing()
    {
        using var admin = await AdminAsync();
        var user = await app.AddUserAsync("dokunma");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync(Page, "SetActive", ("userId", $"{user.Id}"))).StatusCode);
        Assert.True((await app.ReloadAsync(user)).IsActive);
    }

    [Fact]
    public async Task Resetting_the_own_password_keeps_the_admin_logged_in()
    {
        var user = await app.AddUserAsync("kendi", admin: true);
        using var browser = await WebClient.LoggedInAsync(app, "kendi");

        await Ok(browser.PostAsync(Page, "ResetPassword", ("userId", $"{user.Id}"), ("password", "yeni-parola-1")));

        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(Page)).StatusCode);
    }
}

public class LastAdminPageTests(AppFixture app) : IClassFixture<AppFixture>
{
    [Fact]
    public async Task Last_admin_is_told_why_nothing_happened()
    {
        var user = await app.AddUserAsync("tek", admin: true);
        using var browser = await WebClient.LoggedInAsync(app, "tek");

        var response = await browser.PostAsync("/admin/users", "SetActive", ("userId", $"{user.Id}"), ("value", "false"));

        Assert.Contains("Son etkin yönetici devre dışı bırakılamaz.", await WebClient.TextAsync(response));
        Assert.True((await app.ReloadAsync(user)).IsActive);
    }
}
