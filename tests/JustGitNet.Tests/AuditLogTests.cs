using System.Net;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Tests;

public class AuditLogTests(AppFixture app) : IClassFixture<AppFixture>
{
    private async Task<string[]> ReadAsync(string search) =>
        [.. (await app.WithServiceAsync((AuditLog log) => log.ReadAsync(search, 1))).Entries.Reverse().Select(e => $"{e.Actor ?? "-"}|{e.RepoName}|{e.Text}")];

    [Fact]
    public async Task Permissions_and_settings_are_recorded_only_when_they_change()
    {
        var owner = await app.AddUserAsync("kaydeden", admin: true);
        var friend = await app.AddUserAsync("kaydedilen");
        var repo = await app.AddRepoAsync(owner, "kayitli");
        async Task DoAsync(Func<PermissionService, Task<OpResult>> change) => Assert.Equal(OpResult.Ok, await app.WithServiceAsync(change));

        await DoAsync(p => p.SetAccessAsync(owner, repo.Id, friend.Username, AccessLevel.Write));
        await DoAsync(p => p.SetAccessAsync(owner, repo.Id, friend.Username, AccessLevel.Write));
        await DoAsync(p => p.SetForceAsync(owner, repo.Id, friend.Id, true));
        await DoAsync(p => p.SetForceAsync(owner, repo.Id, friend.Id, true));
        await DoAsync(p => p.AddRuleAsync(owner, repo.Id, "main"));
        var rule = await app.WithServiceAsync((AppDbContext db) => db.BranchRules.SingleAsync(r => r.RepositoryId == repo.Id));
        await DoAsync(p => p.SetRuleUserAsync(owner, repo.Id, rule.Id, friend.Id, true));
        await DoAsync(p => p.SetRuleForceAsync(owner, repo.Id, rule.Id, friend.Id, true));
        await DoAsync(p => p.SetRuleUserAsync(owner, repo.Id, rule.Id, friend.Id, false));
        await DoAsync(p => p.RemoveRuleAsync(owner, repo.Id, rule.Id));
        await DoAsync(p => p.SetAccessAsync(owner, repo.Id, friend.Username, null));
        await DoAsync(p => p.SetAccessAsync(owner, repo.Id, friend.Username, null));
        Assert.NotEqual(OpResult.Ok, await app.WithServiceAsync((PermissionService p) => p.AddRuleAsync(friend, repo.Id, "main")));
        await app.WithServiceAsync((RepoService repos) => repos.SetArchivedAsync(owner, repo.Id, true));
        await app.WithServiceAsync((RepoService repos) => repos.SetArchivedAsync(owner, repo.Id, true));
        await app.WithServiceAsync((RepoService repos) => repos.DescribeAsync(owner, repo.Id, "kayitli-yeni", ""));
        await app.WithServiceAsync((RepoService repos) => repos.DeleteAsync(owner, repo.Id, "kaydeden/kayitli-yeni"));

        Assert.Equal(
            [
                "kaydeden|kaydeden/kayitli|repoyu oluşturdu",
                "kaydeden|kaydeden/kayitli|kaydedilen kullanıcısına yazma izni verdi",
                "kaydeden|kaydeden/kayitli|kaydedilen kullanıcısının force yetkisini açtı",
                "kaydeden|kaydeden/kayitli|main branch kuralını ekledi",
                "kaydeden|kaydeden/kayitli|kaydedilen kullanıcısını main kuralına ekledi",
                "kaydeden|kaydeden/kayitli|kaydedilen kullanıcısının main kuralındaki force yetkisini açtı",
                "kaydeden|kaydeden/kayitli|kaydedilen kullanıcısını main kuralından çıkardı",
                "kaydeden|kaydeden/kayitli|main branch kuralını kaldırdı",
                "kaydeden|kaydeden/kayitli|kaydedilen kullanıcısının erişimini kaldırdı",
                "kaydeden|kaydeden/kayitli|repoyu arşivledi",
                "kaydeden|kaydeden/kayitli|reponun adını kayitli-yeni yaptı",
                "kaydeden|kaydeden/kayitli-yeni|repoyu sildi",
            ],
            await ReadAsync("KAYDEDEN/kayitli"));
    }

    [Fact]
    public async Task Accounts_and_tokens_are_recorded_with_the_admin_who_did_it_and_without_secrets()
    {
        await app.AddUserAsync("amir", admin: true);
        await app.AddUserAsync("memur");
        using var admin = await WebClient.LoggedInAsync(app, "amir");
        using var user = await WebClient.LoggedInAsync(app, "memur");
        await admin.GetAsync("/admin/users");
        await admin.PostAsync("/admin/users", "Create", ("username", "stajyer"), ("password", "cok-gizli-parola"));
        var id = await app.WithServiceAsync((AppDbContext db) => db.Users.Where(u => u.Username == "stajyer").Select(u => u.Id).SingleAsync());
        await admin.PostAsync("/admin/users", "SetAdmin", ("userId", $"{id}"), ("value", "true"));
        await admin.PostAsync("/admin/users", "SetAdmin", ("userId", $"{id}"), ("value", "false"));
        await admin.PostAsync("/admin/users", "ResetPassword", ("userId", $"{id}"), ("password", "cok-gizli-parola"));
        await admin.PostAsync("/admin/users", "SetActive", ("userId", $"{id}"), ("value", "false"));
        await user.PostAsync("/account", "CreateToken", ("name", "dizüstü <b>"), ("rights", "read"));
        var token = await app.WithServiceAsync((AppDbContext db) => db.AccessTokens.SingleAsync(t => t.Name == "dizüstü <b>"));
        await user.PostAsync("/account", "RevokeToken", ("id", $"{token.Id}"));

        Assert.Equal(
            [
                "amir||stajyer kullanıcısını oluşturdu", "amir||stajyer kullanıcısını yönetici yaptı", "amir||stajyer kullanıcısının yöneticiliğini aldı",
                "amir||stajyer kullanıcısının şifresini sıfırladı", "amir||stajyer kullanıcısını devre dışı bıraktı",
            ],
            await ReadAsync("stajyer"));
        Assert.Equal(["memur||“dizüstü <b>” adlı token'ı oluşturdu (bütün repolar, salt okunur)", "memur||“dizüstü <b>” adlı token'ı iptal etti"], await ReadAsync("dizüstü"));
        Assert.Contains("-||memur kullanıcısını oluşturdu", await ReadAsync("memur"));
        Assert.Empty(await ReadAsync("cok-gizli"));
        Assert.Empty(await ReadAsync("%"));
        Assert.Empty(await ReadAsync("staj_er"));

        var html = await (await admin.GetAsync("/admin/log?q=memur")).Content.ReadAsStringAsync();
        Assert.Contains("Sunucu komutu", html);
        Assert.DoesNotContain("<b>”", html);
        Assert.NotEqual(HttpStatusCode.OK, (await user.GetAsync("/admin/log")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/admin/log?page=0")).StatusCode);
    }

    [Fact]
    public async Task Pages_lead_to_older_entries()
    {
        await app.AddUserAsync("sayfaci", admin: true);
        await app.WithServiceAsync(async (AuditLog log) =>
        {
            for (var i = 0; i < AuditLog.PageSize + 1; i++)
            {
                await log.AddAsync($"deneme {i}.");
            }

            await log.WriteAsync("başka bir şey");
            return true;
        });

        var first = await app.WithServiceAsync((AuditLog log) => log.ReadAsync("deneme", 1));
        var second = await app.WithServiceAsync((AuditLog log) => log.ReadAsync("deneme", 2));

        Assert.Equal((AuditLog.PageSize, true, "deneme 50."), (first.Entries.Count, first.HasNext, first.Entries[0].Text));
        Assert.Equal((1, false, "deneme 0."), (second.Entries.Count, second.HasNext, second.Entries[0].Text));
        using var web = await WebClient.LoggedInAsync(app, "sayfaci");
        Assert.Contains("/admin/log?page=2&amp;q=deneme", await (await web.GetAsync("/admin/log?q=deneme")).Content.ReadAsStringAsync());
    }
}
