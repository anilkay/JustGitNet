using JustGitNet.Access;
using JustGitNet.Data;

namespace JustGitNet.Tests;

public class AccessServiceTests(AppFixture app) : IClassFixture<AppFixture>
{
    private Task<RepoAccess?> Find(User user, string owner, string repo) =>
        app.WithServiceAsync((AccessService a) => a.FindAsync(user, owner, repo));

    private async Task<BranchRights> Rights(User user, Repository repo, string branch) =>
        await app.WithServiceAsync(async (AccessService a) =>
        {
            var access = await a.FindAsync(user, repo.Owner.Username, repo.Name);
            return (await a.BranchRightsAsync(user, access!))(branch);
        });

    [Fact]
    public async Task Only_people_with_access_find_the_repository()
    {
        var owner = await app.AddUserAsync("sahip1");
        var reader = await app.AddUserAsync("okur1");
        var writer = await app.AddUserAsync("yazar1");
        var stranger = await app.AddUserAsync("yabanci1");
        var admin = await app.AddUserAsync("yonetici1", admin: true);
        var repo = await app.AddRepoAsync(owner, "Proje");
        await app.GrantAsync(repo, reader, AccessLevel.Read);
        await app.GrantAsync(repo, writer, AccessLevel.Write);

        Assert.Null(await Find(stranger, "sahip1", "Proje"));
        Assert.Null(await Find(owner, "sahip1", "olmayan"));
        Assert.Null(await Find(owner, "olmayan", "Proje"));

        Assert.True(await Find(reader, "sahip1", "Proje") is { Level: RepoLevel.Read, CanForce: false });
        Assert.True(await Find(writer, "sahip1", "Proje") is { Level: RepoLevel.Write, CanForce: false });
        Assert.True(await Find(owner, "sahip1", "Proje") is { Level: RepoLevel.Full, CanForce: true });
        Assert.True(await Find(admin, "sahip1", "Proje") is { Level: RepoLevel.Full, CanForce: true });
        Assert.Equal(repo.Id, (await Find(owner, "SAHIP1", "pROJE"))!.Repo.Id);
    }

    [Fact]
    public async Task List_contains_exactly_what_can_be_found()
    {
        var owner = await app.AddUserAsync("sahip2");
        var other = await app.AddUserAsync("diger2");
        var shared = await app.AddRepoAsync(owner, "paylasilan");
        await app.AddRepoAsync(owner, "gizli");
        await app.AddRepoAsync(other, "kendi");
        await app.GrantAsync(shared, other, AccessLevel.Read);

        var visible = await app.WithServiceAsync((AccessService a) => a.ListAsync(other));

        Assert.Equal(["diger2/kendi:Full", "sahip2/paylasilan:Read"],
            visible.Select(v => $"{v.Repo.Owner.Username}/{v.Repo.Name}:{v.Level}"));
    }

    // The columns: repository access, force on the repository, state in the matching rule, expected push and force.
    [Theory]
    [InlineData("write", false, "none", true, false)]
    [InlineData("write", true, "none", true, true)]
    [InlineData("write", true, "absent", false, false)]
    [InlineData("write", true, "listed", true, false)]
    [InlineData("write", false, "listed+force", true, true)]
    [InlineData("read", false, "none", false, false)]
    [InlineData("read", false, "listed+force", false, false)]
    [InlineData("owner", false, "absent", true, true)]
    [InlineData("admin", false, "absent", true, true)]
    public async Task Branch_rights(string role, bool force, string rule, bool canPush, bool canForce)
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        var owner = await app.AddUserAsync("s" + id);
        var user = role == "owner" ? owner : await app.AddUserAsync("u" + id, admin: role == "admin");
        var repo = await app.AddRepoAsync(owner, "depo");
        if (role is "read" or "write")
        {
            await app.GrantAsync(repo, user, role == "read" ? AccessLevel.Read : AccessLevel.Write, force);
        }

        if (rule != "none")
        {
            await app.AddRuleAsync(repo, "main", rule == "absent" ? [] : [(user, rule == "listed+force")]);
        }

        Assert.Equal(new BranchRights(canPush, canForce), await Rights(user, repo, "main"));
    }

    [Fact]
    public async Task Empty_catch_all_rule_with_one_exception()
    {
        var owner = await app.AddUserAsync("sahip3");
        var ali = await app.AddUserAsync("ali3");
        var repo = await app.AddRepoAsync(owner, "depo");
        await app.GrantAsync(repo, ali, AccessLevel.Write);
        await app.AddRuleAsync(repo, "*");
        await app.AddRuleAsync(repo, "dev", (ali, false));

        Assert.True((await Rights(ali, repo, "dev")).CanPush);
        Assert.False((await Rights(ali, repo, "main")).CanPush);
        Assert.False((await Rights(ali, repo, "dev2")).CanPush);
    }
}
