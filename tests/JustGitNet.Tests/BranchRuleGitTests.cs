using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using JustGitNet.Accounts;
using JustGitNet.Data;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Tests;

public class BranchRuleGitTests(AppFixture app) : IClassFixture<AppFixture>, IDisposable
{
    private readonly List<GitClient> _clients = [];

    public void Dispose() => _clients.ForEach(client => client.Dispose());

    private sealed record Member(User User, GitClient Git, string Work);

    private async Task<Member> CloneAsync(User user, Repository repo)
    {
        var git = new GitClient(app.BaseAddress, user.Username, app.TokenOf(user.Username));
        _clients.Add(git);
        return new Member(user, git, await git.CloneAsync(repo.Owner.Username, repo.Name));
    }

    /// <summary>A repository with one commit on main and dev, and "ali" who has write access.</summary>
    private async Task<(Repository Repo, Member Owner, Member Ali)> NewWorldAsync()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        var owner = await app.AddUserAsync("s" + id);
        var ali = await app.AddUserAsync("a" + id);
        var repo = await app.AddRepoAsync(owner, "proje");
        await app.GrantAsync(repo, ali, AccessLevel.Write);
        var ownerClone = await CloneAsync(owner, repo);
        await ownerClone.Git.CommitAsync(ownerClone.Work, "a.txt", "1", "ilk");
        await ownerClone.Git.DoAsync(ownerClone.Work, "push", "--quiet", "origin", "main", "main:dev");
        return (repo, ownerClone, await CloneAsync(ali, repo));
    }

    private static async Task<bool> PushAsync(Member member, params string[] args) =>
        (await member.Git.RunAsync(member.Work, ["push", "origin", .. args])).ExitCode == 0;

    /// <summary>What the server has: branch name to commit id.</summary>
    private static async Task<Dictionary<string, string>> BranchesAsync(Member member) =>
        (await member.Git.DoAsync(member.Work, "ls-remote", "--heads", "origin"))
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Split('\t'))
        .ToDictionary(parts => parts[1]["refs/heads/".Length..], parts => parts[0]);

    private Task ClearRulesAsync(Repository repo) =>
        app.WithServiceAsync((AppDbContext db) => db.BranchRules.Where(r => r.RepositoryId == repo.Id).ExecuteDeleteAsync());

    [Fact]
    public async Task A_refused_branch_does_not_take_those_below_its_name_with_it()
    {
        var (repo, _, ali) = await NewWorldAsync();
        await app.AddRuleAsync(repo, "a");
        await app.AddRuleAsync(repo, "a/b/gizli");

        var push = await ali.Git.RunAsync(ali.Work, "push", "origin", "main:a", "main:a/b/acik", "main:a/b/gizli", "main:c");
        Assert.NotEqual(0, push.ExitCode);
        Assert.Contains("a branch'ine push yetkiniz yok", push.Error);
        Assert.Contains("a/b/gizli branch'ine push yetkiniz yok", push.Error);
        Assert.Equal(["a/b/acik", "c", "dev", "main"], (await BranchesAsync(ali)).Keys.Order(StringComparer.Ordinal));

        // All or nothing stays so.
        Assert.False(await PushAsync(ali, "--atomic", "main:a", "main:a/d"));
        Assert.DoesNotContain("a/d", await BranchesAsync(ali));
    }

    [Fact]
    public async Task Rewriting_and_deleting_need_force()
    {
        var (repo, _, ali) = await NewWorldAsync();
        await ali.Git.CommitAsync(ali.Work, "a.txt", "2", "ikinci");
        Assert.True(await PushAsync(ali, "main:dev"));
        await ali.Git.DoAsync(ali.Work, "commit", "--amend", "--quiet", "-m", "değişti");

        Assert.False(await PushAsync(ali, "--force", "main:dev"));
        Assert.False(await PushAsync(ali, ":dev"));

        await app.GrantAsync(repo, ali.User, AccessLevel.Write, force: true);
        Assert.True(await PushAsync(ali, "--force", "main:dev"));
        Assert.True(await PushAsync(ali, ":dev"));
        Assert.DoesNotContain("dev", (await BranchesAsync(ali)).Keys);

        await app.GrantAsync(repo, ali.User, AccessLevel.Write, force: false);
        Assert.True(await PushAsync(ali, "main:dev"));
        Assert.False(await PushAsync(ali, ":dev"));
    }

    [Fact]
    public async Task Refused_branch_does_not_stop_the_others()
    {
        var (repo, owner, ali) = await NewWorldAsync();
        await app.AddRuleAsync(repo, "main", (owner.User, false));
        var before = await BranchesAsync(ali);
        await ali.Git.CommitAsync(ali.Work, "a.txt", "2", "ikinci");
        var commit = await ali.Git.DoAsync(ali.Work, "rev-parse", "HEAD");

        var push = await ali.Git.RunAsync(ali.Work, "push", "origin", "main", "main:dev");

        Assert.NotEqual(0, push.ExitCode);
        Assert.Contains("JustGitNet: main branch'ine push yetkiniz yok.", push.Error);
        var after = await BranchesAsync(ali);
        Assert.Equal(before["main"], after["main"]);
        Assert.Equal(commit, after["dev"]);

        await ClearRulesAsync(repo);
        await app.AddRuleAsync(repo, "main", (ali.User, false));
        Assert.True(await PushAsync(ali, "main"));
    }

    [Fact]
    public async Task Empty_catch_all_rule_leaves_only_the_exception()
    {
        var (repo, _, ali) = await NewWorldAsync();
        await app.AddRuleAsync(repo, "*");
        await app.AddRuleAsync(repo, "dev", (ali.User, false));
        await ali.Git.CommitAsync(ali.Work, "a.txt", "2", "ikinci");

        Assert.True(await PushAsync(ali, "main:dev"));
        Assert.False(await PushAsync(ali, "main:yeni"));
        Assert.DoesNotContain("yeni", (await BranchesAsync(ali)).Keys);
    }

    [Fact]
    public async Task Rule_works_before_and_after_its_branch_exists()
    {
        var (repo, _, ali) = await NewWorldAsync();
        var veli = await app.AddUserAsync("v" + repo.Owner.Username);
        await app.GrantAsync(repo, veli, AccessLevel.Write);
        var listed = await CloneAsync(veli, repo);
        await app.AddRuleAsync(repo, "release/1.0", (veli, true));

        Assert.False(await PushAsync(ali, "main:refs/heads/release/1.0"));
        Assert.True(await PushAsync(listed, "main:refs/heads/release/1.0"));
        Assert.True(await PushAsync(listed, ":release/1.0"));
        Assert.False(await PushAsync(ali, "main:refs/heads/release/1.0"));
    }

    [Fact]
    public async Task Default_branch_cannot_be_deleted()
    {
        var (_, owner, _) = await NewWorldAsync();
        Assert.False(await PushAsync(owner, ":main"));
        Assert.Contains("main", (await BranchesAsync(owner)).Keys);
    }

    [Fact]
    public async Task Owner_and_admin_need_no_place_in_a_rule()
    {
        var (repo, owner, _) = await NewWorldAsync();
        var admin = await CloneAsync(await app.AddUserAsync("y" + repo.Owner.Username, admin: true), repo);
        await app.AddRuleAsync(repo, "*");

        await owner.Git.CommitAsync(owner.Work, "a.txt", "2", "ikinci");
        Assert.True(await PushAsync(owner, "main"));
        await admin.Git.CommitAsync(admin.Work, "a.txt", "3", "yönetici");
        Assert.True(await PushAsync(admin, "--force", "main"));
    }

    [Fact]
    public async Task Turkish_branch_names_are_matched_and_shown_intact()
    {
        var (repo, _, ali) = await NewWorldAsync();
        await app.AddRuleAsync(repo, "özellik/*");

        var push = await ali.Git.RunAsync(ali.Work, "push", "origin", "main:refs/heads/özellik/şifre");

        Assert.NotEqual(0, push.ExitCode);
        Assert.Contains("JustGitNet: özellik/şifre branch'ine push yetkiniz yok.", push.Error);
    }

    [Fact]
    public async Task Spelling_tricks_do_not_get_past_a_rule()
    {
        var (repo, owner, ali) = await NewWorldAsync();
        await app.AddRuleAsync(repo, "main");
        await ali.Git.CommitAsync(ali.Work, "a.txt", "2", "ikinci");
        Assert.True(await PushAsync(ali, "main:dev"));
        var before = await BranchesAsync(ali);

        foreach (var name in new[] { "refs/heads/main", "refs/heads/MAIN", "refs/Heads/main" })
        {
            var answer = await PostPushAsync(ali.User, repo, before["main"], before["dev"], name);
            Assert.Contains("ng " + name, answer);
            Assert.Equal(before, await BranchesAsync(ali));
        }

        // The same request from someone who may push shows that it was well formed.
        Assert.Contains("ok refs/heads/main", await PostPushAsync(owner.User, repo, before["main"], before["dev"], "refs/heads/main"));
        Assert.Equal(before["dev"], (await BranchesAsync(ali))["main"]);
    }

    // git takes a "!" before a name as "this one after all", and stops at a NUL where a careless reader goes on.
    [Theory]
    [InlineData("report-status", "!refs/heads/main")]
    [InlineData("report-status", "^refs/heads/main")]
    [InlineData("report-status\0 atomic", "!refs/heads/main")]
    [InlineData("report-status\0 atomic", "refs/heads/dev")]
    [InlineData("report-status atomic", "!refs/heads/main")]
    public async Task A_second_command_does_not_take_a_rule_back(string capabilities, string second)
    {
        var (repo, owner, ali) = await NewWorldAsync();
        var first = (await BranchesAsync(ali))["main"];
        await owner.Git.CommitAsync(owner.Work, "a.txt", "2", "ikinci");
        Assert.True(await PushAsync(owner, "main", "main:dev"));
        await app.AddRuleAsync(repo, "main");
        var before = await BranchesAsync(ali);

        // Both one who may write and an agent of the owner try to move main back.
        var agent = await app.WithServiceAsync(async (AccessTokenService tokens) => (await tokens.CreateAsync(owner.User, "agent", null, TokenRights.Agent)).Token!);
        foreach (var token in new[] { app.TokenOf(ali.User.Username), agent })
        {
            var user = token == agent ? owner.User : ali.User;
            var list = Packet($"{before["main"]} {first} refs/heads/main\0{capabilities}") + Packet($"{before["dev"]} {first} {second}") + "0000";
            var answer = await PostAsync(user, repo, new ByteArrayContent([.. Encoding.UTF8.GetBytes(list), .. EmptyPack()]), token);

            Assert.Equal(before["main"], (await BranchesAsync(ali))["main"]);
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        }
    }

    [Fact]
    public async Task Replace_refs_do_not_get_past_the_force_check()
    {
        var (_, _, ali) = await NewWorldAsync();
        var original = (await BranchesAsync(ali))["main"];
        await ali.Git.DoAsync(ali.Work, "switch", "--quiet", "--orphan", "baska");
        await ali.Git.CommitAsync(ali.Work, "b.txt", "b", "geçmiş silindi");
        Assert.False(await PushAsync(ali, "--force", "baska:main"));

        // Tells git to pretend that the unrelated commit descends from the current one.
        await ali.Git.DoAsync(ali.Work, "replace", "--graft", "baska", original);
        await PushAsync(ali, "refs/replace/*:refs/replace/*");

        Assert.False(await PushAsync(ali, "--force", "baska:main"));
        Assert.Equal(original, (await BranchesAsync(ali))["main"]);
    }

    [Fact]
    public async Task Atomic_push_is_all_or_nothing()
    {
        var (repo, _, ali) = await NewWorldAsync();
        await app.AddRuleAsync(repo, "main");
        var before = await BranchesAsync(ali);
        await ali.Git.CommitAsync(ali.Work, "a.txt", "2", "ikinci");
        await ali.Git.DoAsync(ali.Work, "tag", "v1");

        var push = await ali.Git.RunAsync(ali.Work, "push", "--atomic", "origin", "main", "main:dev", "v1");

        Assert.NotEqual(0, push.ExitCode);
        Assert.Contains("JustGitNet: main branch'ine push yetkiniz yok.", push.Error);
        Assert.Equal(before, await BranchesAsync(ali));
        Assert.Empty(await ali.Git.DoAsync(ali.Work, "ls-remote", "--tags", "origin"));
        Assert.True(await PushAsync(ali, "--atomic", "main:dev", "v1"));
    }

    [Fact]
    public async Task Access_taken_away_during_a_push_counts()
    {
        var (repo, _, ali) = await NewWorldAsync();
        var tip = (await BranchesAsync(ali))["main"];
        byte[] emptyPack = [.. "PACK"u8, 0, 0, 0, 2, 0, 0, 0, 0];
        byte[] body = [.. Encoding.UTF8.GetBytes(Packet($"{new string('0', 40)} {tip} refs/heads/gec\0report-status") + "0000"), .. emptyPack, .. SHA1.HashData(emptyPack)];
        var content = new PausedContent(body);

        var push = PostAsync(ali.User, repo, content);
        await content.Paused;
        await Task.Delay(TimeSpan.FromSeconds(1)); // the server has let the request in and waits for the rest
        await app.WithServiceAsync((AppDbContext db) => db.RepositoryAccess.Where(a => a.UserId == ali.User.Id).ExecuteDeleteAsync());
        content.Continue();

        Assert.Equal(HttpStatusCode.Forbidden, (await push).StatusCode);
    }

    /// <summary>Sends ten bytes, then waits.</summary>
    private sealed class PausedContent(byte[] body) : HttpContent
    {
        private readonly TaskCompletionSource _paused = new();
        private readonly TaskCompletionSource _continue = new();

        public Task Paused => _paused.Task;

        public void Continue() => _continue.SetResult();

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(body.AsMemory(0, 10));
            await stream.FlushAsync();
            _paused.SetResult();
            await _continue.Task;
            await stream.WriteAsync(body.AsMemory(10));
        }

        protected override bool TryComputeLength(out long length)
        {
            length = body.Length;
            return true;
        }
    }

    [Fact]
    public async Task Malformed_and_oversized_lists_are_refused()
    {
        var (repo, _, ali) = await NewWorldAsync();
        await app.AddRuleAsync(repo, "*");

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(ali.User, repo, "0003"u8.ToArray())).StatusCode);

        var many = string.Concat(Enumerable.Range(0, 101).Select(i => Packet($"{new string('0', 40)} {new string('a', 40)} refs/heads/b{i}\0report-status")));
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(ali.User, repo, Encoding.ASCII.GetBytes(many + "0000"))).StatusCode);
    }

    [Fact]
    public async Task A_push_that_was_refused_entirely_is_not_the_last_push()
    {
        var (repo, _, ali) = await NewWorldAsync();
        Task<DateTimeOffset?> LastPush() => app.WithServiceAsync((AppDbContext db) =>
            db.Repositories.Where(r => r.Id == repo.Id).Select(r => r.LastPushAt).SingleAsync());
        var before = await LastPush();
        await app.AddRuleAsync(repo, "*");
        await ali.Git.CommitAsync(ali.Work, "a.txt", "2", "ikinci");

        Assert.False(await PushAsync(ali, "main"));

        Assert.Equal(before, await LastPush());
    }

    [Fact]
    public async Task A_branch_has_no_second_name_where_the_disk_sees_only_one()
    {
        var (repo, owner, _) = await NewWorldAsync();
        var before = await BranchesAsync(owner);

        // On such a disk this would delete the default branch, which git itself protects by its exact name only.
        var answer = await PostPushAsync(owner.User, repo, before["main"], new string('0', 40), "refs/heads/MAIN");

        Assert.Equal(before, await BranchesAsync(owner));
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains("ng refs/heads/MAIN", answer);
        }
    }

    private static string Packet(string line) => $"{Encoding.UTF8.GetByteCount(line) + 4:x4}{line}";

    /// <summary>Sends an update without the git client, which would refuse to spell a branch this way.</summary>
    private async Task<string> PostPushAsync(User user, Repository repo, string oldId, string newId, string refName)
    {
        byte[] emptyPack = [.. "PACK"u8, 0, 0, 0, 2, 0, 0, 0, 0];
        byte[] body = [.. Encoding.UTF8.GetBytes(Packet($"{oldId} {newId} {refName}\0report-status") + "0000"), .. emptyPack, .. SHA1.HashData(emptyPack)];
        var response = await PostAsync(user, repo, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static byte[] EmptyPack()
    {
        byte[] pack = [.. "PACK"u8, 0, 0, 0, 2, 0, 0, 0, 0];
        return [.. pack, .. SHA1.HashData(pack)];
    }

    private Task<HttpResponseMessage> PostAsync(User user, Repository repo, byte[] body) =>
        PostAsync(user, repo, new ByteArrayContent(body));

    private async Task<HttpResponseMessage> PostAsync(User user, Repository repo, HttpContent content, string? token = null)
    {
        using var http = new HttpClient { BaseAddress = app.BaseAddress };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user.Username}:{token ?? app.TokenOf(user.Username)}")));
        return await http.PostAsync($"/{repo.Owner.Username}/{repo.Name}.git/git-receive-pack", content);
    }
}
