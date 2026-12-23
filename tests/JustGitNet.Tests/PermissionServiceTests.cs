using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Tests;

public class PermissionServiceTests(AppFixture app) : IClassFixture<AppFixture>
{
    private sealed record World(User Owner, User Admin, User Writer, User Reader, Repository Repo);

    private async Task<World> CreateWorldAsync()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        var world = new World(
            await app.AddUserAsync("s" + id),
            await app.AddUserAsync("y" + id, admin: true),
            await app.AddUserAsync("w" + id),
            await app.AddUserAsync("r" + id),
            null!);
        var repo = await app.AddRepoAsync(world.Owner, "depo");
        await app.GrantAsync(repo, world.Writer, AccessLevel.Write);
        await app.GrantAsync(repo, world.Reader, AccessLevel.Read);
        return world with { Repo = repo };
    }

    private async Task<OpStatus> Do(Func<PermissionService, Task<OpResult>> action) =>
        (await app.WithServiceAsync(action)).Status;

    private Task<List<BranchRule>> Rules(Repository repo) =>
        app.WithServiceAsync((AppDbContext db) =>
            db.BranchRules.AsNoTracking().Include(r => r.Users).Where(r => r.RepositoryId == repo.Id).ToListAsync());

    private Task<RepositoryAccess?> Access(Repository repo, User user) =>
        app.WithServiceAsync((AppDbContext db) =>
            db.RepositoryAccess.AsNoTracking().SingleOrDefaultAsync(a => a.RepositoryId == repo.Id && a.UserId == user.Id));

    [Fact]
    public async Task Owner_and_admin_manage_access()
    {
        var w = await CreateWorldAsync();
        var guest = await app.AddUserAsync("g" + w.Owner.Username);

        Assert.Equal(OpStatus.Ok, await Do(p => p.SetAccessAsync(w.Owner, w.Repo.Id, guest.Username, AccessLevel.Read)));
        Assert.Equal(AccessLevel.Read, (await Access(w.Repo, guest))!.Level);
        Assert.Equal(OpStatus.Ok, await Do(p => p.SetAccessAsync(w.Admin, w.Repo.Id, guest.Username.ToUpperInvariant(), AccessLevel.Write)));
        Assert.Equal(AccessLevel.Write, (await Access(w.Repo, guest))!.Level);
        Assert.Equal(OpStatus.Ok, await Do(p => p.SetAccessAsync(w.Owner, w.Repo.Id, guest.Username, null)));
        Assert.Null(await Access(w.Repo, guest));
    }

    [Fact]
    public async Task Access_needs_an_existing_active_user_other_than_the_owner()
    {
        var w = await CreateWorldAsync();
        var closed = await app.AddUserAsync("k" + w.Owner.Username);
        await app.WithServiceAsync((AccountService a) => a.SetActiveAsync(closed.Id, false));

        foreach (var name in new[] { "hic-yok", "", closed.Username, w.Owner.Username })
        {
            Assert.Equal(OpStatus.Invalid, await Do(p => p.SetAccessAsync(w.Owner, w.Repo.Id, name, AccessLevel.Read)));
        }
    }

    [Fact]
    public async Task Others_manage_nothing()
    {
        var w = await CreateWorldAsync();
        await app.AddRuleAsync(w.Repo, "main");
        var rule = Assert.Single(await Rules(w.Repo));

        foreach (var actor in new[] { w.Writer, w.Reader })
        {
            Assert.Equal(OpStatus.Forbidden, await Do(p => p.SetAccessAsync(actor, w.Repo.Id, w.Reader.Username, AccessLevel.Write)));
            Assert.Equal(OpStatus.Forbidden, await Do(p => p.SetForceAsync(actor, w.Repo.Id, w.Writer.Id, true)));
            Assert.Equal(OpStatus.Forbidden, await Do(p => p.AddRuleAsync(actor, w.Repo.Id, "dev")));
            Assert.Equal(OpStatus.Forbidden, await Do(p => p.RemoveRuleAsync(actor, w.Repo.Id, rule.Id)));
            Assert.Equal(OpStatus.Forbidden, await Do(p => p.SetRuleUserAsync(actor, w.Repo.Id, rule.Id, w.Writer.Id, true)));
            Assert.Equal(OpStatus.Forbidden, await Do(p => p.SetRuleForceAsync(actor, w.Repo.Id, rule.Id, w.Writer.Id, true)));
        }

        // Someone with no access must not learn that the repository exists.
        var stranger = await app.AddUserAsync("x" + w.Owner.Username);
        Assert.Equal(OpStatus.NotFound, await Do(p => p.AddRuleAsync(stranger, w.Repo.Id, "dev")));
    }

    [Fact]
    public async Task Only_an_admin_grants_force()
    {
        var w = await CreateWorldAsync();
        await app.AddRuleAsync(w.Repo, "main", (w.Writer, false));
        var rule = Assert.Single(await Rules(w.Repo));

        Assert.Equal(OpStatus.Forbidden, await Do(p => p.SetForceAsync(w.Owner, w.Repo.Id, w.Writer.Id, true)));
        Assert.Equal(OpStatus.Forbidden, await Do(p => p.SetRuleForceAsync(w.Owner, w.Repo.Id, rule.Id, w.Writer.Id, true)));

        Assert.Equal(OpStatus.Ok, await Do(p => p.SetForceAsync(w.Admin, w.Repo.Id, w.Writer.Id, true)));
        Assert.Equal(OpStatus.Ok, await Do(p => p.SetRuleForceAsync(w.Admin, w.Repo.Id, rule.Id, w.Writer.Id, true)));
        Assert.True((await Access(w.Repo, w.Writer))!.CanForce);
        Assert.True(Assert.Single(Assert.Single(await Rules(w.Repo)).Users).CanForce);
    }

    [Fact]
    public async Task Readers_get_neither_force_nor_a_place_in_a_rule()
    {
        var w = await CreateWorldAsync();
        await app.AddRuleAsync(w.Repo, "main");
        var rule = Assert.Single(await Rules(w.Repo));

        Assert.Equal(OpStatus.Invalid, await Do(p => p.SetForceAsync(w.Admin, w.Repo.Id, w.Reader.Id, true)));
        Assert.Equal(OpStatus.Invalid, await Do(p => p.SetRuleUserAsync(w.Owner, w.Repo.Id, rule.Id, w.Reader.Id, true)));
        Assert.Equal(OpStatus.Invalid, await Do(p => p.SetRuleForceAsync(w.Admin, w.Repo.Id, rule.Id, w.Writer.Id, true)));
    }

    [Theory]
    [InlineData(AccessLevel.Read)]
    [InlineData(null)]
    public async Task Losing_write_access_loses_force_and_rules_for_good(AccessLevel? lower)
    {
        var w = await CreateWorldAsync();
        await app.GrantAsync(w.Repo, w.Writer, AccessLevel.Write, force: true);
        await app.AddRuleAsync(w.Repo, "main", (w.Writer, true));

        await Do(p => p.SetAccessAsync(w.Owner, w.Repo.Id, w.Writer.Username, lower));
        Assert.Equal(OpStatus.Ok, await Do(p => p.SetAccessAsync(w.Owner, w.Repo.Id, w.Writer.Username, AccessLevel.Write)));

        Assert.False((await Access(w.Repo, w.Writer))!.CanForce);
        Assert.Empty(Assert.Single(await Rules(w.Repo)).Users);
    }

    [Fact]
    public async Task Saving_the_same_level_keeps_force()
    {
        var w = await CreateWorldAsync();
        await app.GrantAsync(w.Repo, w.Writer, AccessLevel.Write, force: true);

        await Do(p => p.SetAccessAsync(w.Owner, w.Repo.Id, w.Writer.Username, AccessLevel.Write));

        Assert.True((await Access(w.Repo, w.Writer))!.CanForce);
    }

    [Fact]
    public async Task Rules_are_added_changed_and_removed()
    {
        var w = await CreateWorldAsync();

        Assert.Equal(OpStatus.Ok, await Do(p => p.AddRuleAsync(w.Owner, w.Repo.Id, "release/*")));
        Assert.Equal(OpStatus.Invalid, await Do(p => p.AddRuleAsync(w.Owner, w.Repo.Id, "Release/*")));
        Assert.Equal(OpStatus.Invalid, await Do(p => p.AddRuleAsync(w.Owner, w.Repo.Id, "a..b")));
        var rule = Assert.Single(await Rules(w.Repo));

        Assert.Equal(OpStatus.Ok, await Do(p => p.SetRuleUserAsync(w.Owner, w.Repo.Id, rule.Id, w.Writer.Id, true)));
        Assert.Equal(OpStatus.Ok, await Do(p => p.SetRuleUserAsync(w.Owner, w.Repo.Id, rule.Id, w.Writer.Id, true)));
        Assert.Equal(w.Writer.Id, Assert.Single(Assert.Single(await Rules(w.Repo)).Users).UserId);
        Assert.Equal(OpStatus.Ok, await Do(p => p.SetRuleUserAsync(w.Owner, w.Repo.Id, rule.Id, w.Writer.Id, false)));
        Assert.Empty(Assert.Single(await Rules(w.Repo)).Users);

        Assert.Equal(OpStatus.Ok, await Do(p => p.RemoveRuleAsync(w.Owner, w.Repo.Id, rule.Id)));
        Assert.Empty(await Rules(w.Repo));
    }

    [Fact]
    public async Task Turkish_letters_do_not_allow_a_second_rule_for_the_same_name()
    {
        var w = await CreateWorldAsync();
        Assert.Equal(OpStatus.Ok, await Do(p => p.AddRuleAsync(w.Owner, w.Repo.Id, "özellik/*")));
        Assert.Equal(OpStatus.Invalid, await Do(p => p.AddRuleAsync(w.Owner, w.Repo.Id, "ÖZELLIK/*")));
    }

    [Fact]
    public async Task A_rule_is_reached_only_through_its_own_repository()
    {
        var w = await CreateWorldAsync();
        var foreign = await CreateWorldAsync();
        await app.AddRuleAsync(foreign.Repo, "main");
        var rule = Assert.Single(await Rules(foreign.Repo));

        Assert.Equal(OpStatus.NotFound, await Do(p => p.RemoveRuleAsync(w.Owner, w.Repo.Id, rule.Id)));
        Assert.Equal(OpStatus.NotFound, await Do(p => p.SetRuleUserAsync(w.Owner, w.Repo.Id, rule.Id, w.Writer.Id, true)));
        Assert.Equal(OpStatus.NotFound, await Do(p => p.SetRuleForceAsync(w.Admin, w.Repo.Id, rule.Id, w.Writer.Id, true)));
        Assert.Single(await Rules(foreign.Repo));
    }
}
