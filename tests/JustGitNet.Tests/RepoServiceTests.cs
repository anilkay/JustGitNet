using System.Net;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

public class RepoServiceTests(AppFixture app) : IClassFixture<AppFixture>
{
    private string ReposPath => Path.Combine(app.DataPath, "repos");

    private string PathOf(Repository repo) => Path.Combine(ReposPath, $"{repo.Id}.git");

    private async Task<OpStatus> Delete(User actor, Repository repo, string confirmation) =>
        (await app.WithServiceAsync((RepoService r) => r.DeleteAsync(actor, repo.Id, confirmation))).Status;

    [Fact]
    public async Task Creation_makes_an_empty_bare_repository_without_hooks()
    {
        var owner = await app.AddUserAsync("kuran");
        var repo = await app.AddRepoAsync(owner, "Yeni.Proje");

        Assert.Equal("ref: refs/heads/main", (await File.ReadAllTextAsync(Path.Combine(PathOf(repo), "HEAD"))).Trim());
        Assert.False(Directory.Exists(Path.Combine(PathOf(repo), "hooks")));
    }

    [Fact]
    public async Task Refused_creation_leaves_nothing_behind()
    {
        var owner = await app.AddUserAsync("tekrar");
        await app.AddRepoAsync(owner, "proje");
        var before = Directory.GetDirectories(ReposPath).Length;

        foreach (var name in new[] { "PROJE", "", "a.git", "../kacak" })
        {
            var (result, repo) = await app.WithServiceAsync((RepoService r) => r.CreateAsync(owner, name));
            Assert.Equal(OpStatus.Invalid, result.Status);
            Assert.Null(repo);
        }

        Assert.Equal(before, Directory.GetDirectories(ReposPath).Length);
        Assert.Equal(1, await app.WithServiceAsync((AppDbContext db) => db.Repositories.CountAsync(r => r.OwnerId == owner.Id)));
    }

    [Fact]
    public async Task Two_owners_may_use_the_same_name()
    {
        await app.AddRepoAsync(await app.AddUserAsync("birinci"), "ortak");
        await app.AddRepoAsync(await app.AddUserAsync("ikinci"), "ortak");
    }

    [Fact]
    public async Task Deletion_needs_the_exact_name_and_the_right_person()
    {
        var owner = await app.AddUserAsync("silen");
        var writer = await app.AddUserAsync("yazan");
        var stranger = await app.AddUserAsync("yabanci");
        var repo = await app.AddRepoAsync(owner, "Proje");
        await app.GrantAsync(repo, writer, AccessLevel.Write);

        Assert.Equal(OpStatus.Invalid, await Delete(owner, repo, "Proje"));
        Assert.Equal(OpStatus.Invalid, await Delete(owner, repo, ""));
        Assert.Equal(OpStatus.Forbidden, await Delete(writer, repo, "silen/Proje"));
        Assert.Equal(OpStatus.NotFound, await Delete(stranger, repo, "silen/Proje"));
        Assert.True(Directory.Exists(PathOf(repo)));

        Assert.Equal(OpStatus.Ok, await Delete(owner, repo, "silen/Proje"));
        Assert.False(Directory.Exists(PathOf(repo)));
    }

    [Fact]
    public async Task Deletion_removes_read_only_objects_and_all_permissions()
    {
        var owner = await app.AddUserAsync("dolu");
        var writer = await app.AddUserAsync("dolu-yazan");
        var repo = await app.AddRepoAsync(owner, "proje");
        await app.GrantAsync(repo, writer, AccessLevel.Write);
        await app.AddRuleAsync(repo, "main", (writer, false));
        var git = app.Services.GetRequiredService<GitRunner>();
        var stored = await git.RunAsync(["--git-dir", PathOf(repo), "hash-object", "-w", Path.Combine(PathOf(repo), "HEAD")]);
        Assert.Equal(0, stored.ExitCode);

        Assert.Equal(OpStatus.Ok, await Delete(owner, repo, "dolu/proje"));

        Assert.False(Directory.Exists(PathOf(repo)));
        await app.WithServiceAsync(async (AppDbContext db) =>
        {
            Assert.False(await db.RepositoryAccess.AnyAsync(a => a.RepositoryId == repo.Id));
            Assert.False(await db.BranchRules.AnyAsync(r => r.RepositoryId == repo.Id));
            return true;
        });
    }

    [Fact]
    public async Task A_leftover_folder_never_becomes_part_of_a_new_repository()
    {
        // Happens when an older database backup is restored next to newer repositories.
        var owner = await app.AddUserAsync("yedekten");
        var last = await app.AddRepoAsync(owner, "once");
        var leftover = Path.Combine(ReposPath, $"{last.Id + 1}.git");
        Directory.CreateDirectory(leftover);
        await File.WriteAllTextAsync(Path.Combine(leftover, "secret"), "someone else's");

        var repo = await app.AddRepoAsync(owner, "sonra");

        Assert.Equal(last.Id + 1, repo.Id);
        Assert.False(File.Exists(Path.Combine(PathOf(repo), "secret")));
        var kept = Assert.Single(Directory.GetDirectories(ReposPath, $"{repo.Id}.git.orphan-*"));
        Assert.True(File.Exists(Path.Combine(kept, "secret")));
    }

    [Fact]
    public async Task Pages_create_and_list_repositories()
    {
        var owner = await app.AddUserAsync("sayfa");
        var guest = await app.AddUserAsync("misafir");
        using var browser = await WebClient.LoggedInAsync(app, "sayfa");
        Assert.Contains("Henüz repo yok", await browser.GetTextAsync("/"));

        var created = await browser.PostAsync("/repos/new", "", ("Name", "Web.Proje"));
        Assert.Equal("/sayfa/Web.Proje", created.Headers.Location!.OriginalString);
        await browser.PostAsync("/repos/new", "", ("Name", "gizli"));
        var refused = await browser.PostAsync("/repos/new", "", ("Name", "web.proje"));
        Assert.Contains("Bu adda bir reponuz var.", await WebClient.TextAsync(refused));

        var repo = await app.WithServiceAsync((AppDbContext db) => db.Repositories.SingleAsync(r => r.Name == "Web.Proje"));
        await app.GrantAsync(repo, guest, AccessLevel.Read);
        using var other = await WebClient.LoggedInAsync(app, "misafir");
        var html = await other.GetTextAsync("/");
        Assert.Contains("Web.Proje", html);
        Assert.Contains("Okuma", html);
        Assert.Contains("Henüz push yok", html);
        Assert.DoesNotContain("gizli", html);
    }
}

public class BrokenGitTests
{
    [Fact]
    public async Task Failed_git_init_leaves_no_record()
    {
        var app = new AppFixture();
        await app.InitializeAsync();
        try
        {
            var owner = await app.AddUserAsync("ali");
            // A file in the way of the repositories folder makes git init fail.
            Directory.Delete(Path.Combine(app.DataPath, "repos"));
            await File.WriteAllTextAsync(Path.Combine(app.DataPath, "repos"), "");

            await Assert.ThrowsAsync<InvalidOperationException>(() => app.WithServiceAsync((RepoService r) => r.CreateAsync(owner, "proje")));

            Assert.False(await app.WithServiceAsync((AppDbContext db) => db.Repositories.AnyAsync()));
        }
        finally
        {
            await app.DisposeAsync();
        }
    }
}
