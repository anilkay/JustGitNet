using System.Net;
using System.Net.Http.Headers;
using System.Text;
using JustGitNet.Accounts;
using JustGitNet.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

public class GitHttpTests(AppFixture app) : IClassFixture<AppFixture>, IDisposable
{
    private readonly List<GitClient> _clients = [];

    private GitClient Client(User user)
    {
        var client = new GitClient(app.BaseAddress, user.Username, app.TokenOf(user.Username));
        _clients.Add(client);
        return client;
    }

    public void Dispose() => _clients.ForEach(client => client.Dispose());

    private string Credentials(User user) => $"{user.Username}:{app.TokenOf(user.Username)}";

    private static string NewName(string prefix) => prefix + Guid.NewGuid().ToString("N")[..8];

    private async Task<(User Owner, Repository Repo)> NewRepoAsync()
    {
        var owner = await app.AddUserAsync(NewName("s"));
        return (owner, await app.AddRepoAsync(owner, "proje"));
    }

    private async Task<HttpResponseMessage> GetAsync(string path, string? credentials = null, string? protocol = null)
    {
        using var http = new HttpClient { BaseAddress = app.BaseAddress };
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (credentials is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials)));
        }

        if (protocol is not null)
        {
            request.Headers.TryAddWithoutValidation("Git-Protocol", protocol);
        }

        return await http.SendAsync(request);
    }

    private static string Refs(Repository repo, string service = "git-upload-pack") =>
        $"/{repo.Owner.Username}/{repo.Name}.git/info/refs?service={service}";

    [Fact]
    public async Task Pushed_work_arrives_in_another_clone()
    {
        var (owner, repo) = await NewRepoAsync();
        var git = Client(owner);
        var first = await git.CloneAsync(owner.Username, "proje");
        await git.CommitAsync(first, "oku.txt", "merhaba dünya", "İlk sürüm");
        await git.DoAsync(first, "push", "--quiet", "origin", "main");

        var second = await git.CloneAsync(owner.Username, "PROJE");

        Assert.Equal("merhaba dünya", await File.ReadAllTextAsync(Path.Combine(second, "oku.txt")));
        Assert.Equal("İlk sürüm", await git.DoAsync(second, "log", "-1", "--format=%s"));
        var saved = await app.WithServiceAsync((AppDbContext db) => db.Repositories.AsNoTracking().SingleAsync(r => r.Id == repo.Id));
        Assert.InRange(DateTimeOffset.UtcNow - saved.LastPushAt!.Value, TimeSpan.Zero, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Visitors_without_credentials_learn_nothing()
    {
        var (_, repo) = await NewRepoAsync();
        foreach (var path in new[] { Refs(repo), "/yok/yok.git/info/refs?service=git-upload-pack" })
        {
            var response = await GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Basic realm=\"JustGitNet\"", response.Headers.WwwAuthenticate.ToString());
        }
    }

    [Theory]
    [InlineData("Basic !!!")]
    [InlineData("Basic YWxp")] // "ali", without a colon
    [InlineData("Basic /////w==")] // not UTF-8
    [InlineData("Bearer abc")]
    public async Task Unusable_credentials_are_no_credentials(string header)
    {
        var (_, repo) = await NewRepoAsync();
        using var http = new HttpClient { BaseAddress = app.BaseAddress };
        var request = new HttpRequestMessage(HttpMethod.Get, Refs(repo));
        request.Headers.TryAddWithoutValidation("Authorization", header);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Status_depends_on_access()
    {
        var (_, repo) = await NewRepoAsync();
        var reader = await app.AddUserAsync(NewName("r"));
        var stranger = await app.AddUserAsync(NewName("x"));
        await app.GrantAsync(repo, reader, AccessLevel.Read);

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(Refs(repo), Credentials(reader))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(Refs(repo, "git-receive-pack"), Credentials(reader))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(Refs(repo), Credentials(stranger))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(Refs(repo, "git-receive-pack"), Credentials(stranger))).StatusCode);
    }

    [Fact]
    public async Task Posting_a_pack_needs_write_access_too()
    {
        var (_, repo) = await NewRepoAsync();
        var reader = await app.AddUserAsync(NewName("r"));
        await app.GrantAsync(repo, reader, AccessLevel.Read);
        using var http = new HttpClient { BaseAddress = app.BaseAddress };
        async Task<HttpStatusCode> Post(string? credentials)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"/{repo.Owner.Username}/proje.git/git-receive-pack")
            {
                Content = new StringContent("0000"),
            };
            if (credentials is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials)));
            }

            return (await http.SendAsync(request)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await Post(null));
        Assert.Equal(HttpStatusCode.Forbidden, await Post(Credentials(reader)));
        Assert.Equal(HttpStatusCode.OK, await Post(Credentials(repo.Owner)));

        // That body was git's probe before a large push, not a push.
        Assert.Null((await app.WithServiceAsync((AppDbContext db) => db.Repositories.AsNoTracking().SingleAsync(r => r.Id == repo.Id))).LastPushAt);
    }

    [Theory]
    [InlineData("info/refs")]
    [InlineData("info/refs?service=git-upload-archive")]
    public async Task Other_services_are_refused(string address)
    {
        var (owner, _) = await NewRepoAsync();
        var response = await GetAsync($"/{owner.Username}/proje.git/{address}", Credentials(owner));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("HEAD")]
    [InlineData("config")]
    [InlineData("objects/info/packs")]
    public async Task Repository_files_are_not_served(string file)
    {
        var (owner, _) = await NewRepoAsync();
        var response = await GetAsync($"/{owner.Username}/proje.git/{file}", Credentials(owner));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Taking_access_away_works_at_once()
    {
        var (owner, repo) = await NewRepoAsync();
        var reader = await app.AddUserAsync(NewName("r"));
        await app.GrantAsync(repo, reader, AccessLevel.Read);
        var readerGit = Client(reader);
        var ownerGit = Client(owner);
        var readerClone = await readerGit.CloneAsync(owner.Username, "proje");
        var ownerClone = await ownerGit.CloneAsync(owner.Username, "proje");

        await app.WithServiceAsync((AppDbContext db) => db.RepositoryAccess.Where(a => a.UserId == reader.Id).ExecuteDeleteAsync());
        Assert.NotEqual(0, (await readerGit.RunAsync(readerClone, "fetch")).ExitCode);

        Assert.Equal(0, (await ownerGit.RunAsync(ownerClone, "fetch")).ExitCode);
        await app.WithServiceAsync((AccountService a) => a.SetActiveAsync(owner.Id, false));
        Assert.NotEqual(0, (await ownerGit.RunAsync(ownerClone, "fetch")).ExitCode);
    }

    [Theory]
    [InlineData("master", "master")]
    [InlineData("main", "master", "main")]
    [InlineData("master", "zeta", "alfa", "master")]
    [InlineData("a", "b", "a")]
    public async Task Default_branch_follows_the_first_push(string expected, params string[] branches)
    {
        var (owner, _) = await NewRepoAsync();
        var git = Client(owner);
        var work = git.NewFolder();
        await git.DoAsync(work, "init", "--quiet", "-b", branches[0]);
        await git.CommitAsync(work, "a.txt", "a", "ilk");
        foreach (var branch in branches.Skip(1))
        {
            await git.DoAsync(work, "branch", branch);
        }

        await git.DoAsync(work, ["push", "--quiet", git.UrlOf(owner.Username, "proje"), .. branches]);

        var clone = await git.CloneAsync(owner.Username, "proje");
        Assert.Equal(expected, await git.DoAsync(clone, "branch", "--show-current"));
        Assert.True(File.Exists(Path.Combine(clone, "a.txt")));
    }

    [Fact]
    public async Task Protocol_version_two_is_used()
    {
        var (owner, repo) = await NewRepoAsync();
        var git = Client(owner);
        git.Environment["GIT_TRACE_PACKET"] = "1";
        Assert.Contains("version 2", (await git.RunAsync(git.NewFolder(), "ls-remote", git.UrlOf(owner.Username, "proje"))).Error);

        var credentials = Credentials(owner);
        Assert.Contains("version 2", await (await GetAsync(Refs(repo), credentials, "version=2")).Content.ReadAsStringAsync());
        Assert.DoesNotContain("version 2", await (await GetAsync(Refs(repo), credentials, "version=2; rm")).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Advertisement_has_the_headers_git_expects()
    {
        var (owner, repo) = await NewRepoAsync();
        var response = await GetAsync(Refs(repo), Credentials(owner));

        Assert.Equal("application/x-git-upload-pack-advertisement", response.Content.Headers.ContentType!.ToString());
        Assert.True(response.Headers.CacheControl!.NoCache);
        Assert.StartsWith("001e# service=git-upload-pack\n0000", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Compressed_requests_are_understood()
    {
        var (owner, _) = await NewRepoAsync();
        var git = Client(owner);
        var ahead = await git.CloneAsync(owner.Username, "proje");
        await git.CommitAsync(ahead, "a.txt", "a", "ortak");
        await git.DoAsync(ahead, "push", "--quiet", "origin", "main");
        var other = await git.CloneAsync(owner.Username, "proje");
        await git.CommitAsync(other, "b.txt", "b", "sunucudaki yeni commit");
        await git.DoAsync(other, "push", "--quiet", "origin", "main");

        // Many commits the server does not know make the request long enough for git to compress it.
        // They are newer than the shared one, because git mentions the newest first.
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var commits = string.Concat(Enumerable.Range(0, 400).Select(i =>
            $"commit refs/heads/main\ncommitter x <x@example.com> {now + i} +0000\ndata 1\nx\n{(i == 0 ? "from refs/heads/main^0\n" : "")}\n"));
        Assert.Equal(0, (await git.RunWithInputAsync(ahead, commits, "fast-import", "--quiet")).ExitCode);
        git.Environment["GIT_TRACE_CURL"] = "1";

        var fetched = await git.RunAsync(ahead, "fetch", "origin");

        Assert.True(fetched.ExitCode == 0, fetched.Error[^Math.Min(500, fetched.Error.Length)..]);
        Assert.Contains("content-encoding: gzip", fetched.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("sunucudaki yeni commit", await git.DoAsync(ahead, "log", "-1", "--format=%s", "origin/main"));
    }

    [Fact]
    public async Task Many_people_can_work_at_the_same_time()
    {
        var (owner, repo) = await NewRepoAsync();
        var ownerGit = Client(owner);
        var start = await ownerGit.CloneAsync(owner.Username, "proje");
        await ownerGit.CommitAsync(start, "a.txt", "a", "ortak");
        await ownerGit.DoAsync(start, "push", "--quiet", "origin", "main");
        var names = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            var user = await app.AddUserAsync(NewName("e"));
            await app.GrantAsync(repo, user, AccessLevel.Write);
            Client(user);
            names.Add(user.Username);
        }

        var people = names.Zip(_clients.Skip(1), (name, git) => (Name: name, Git: git)).ToList();
        var folders = await Task.WhenAll(people.Select(async person =>
        {
            var work = await person.Git.CloneAsync(owner.Username, "proje");
            await person.Git.CommitAsync(work, person.Name + ".txt", person.Name, person.Name);
            return work;
        }));

        // Everybody has a branch of their own, while others are cloning.
        await Task.WhenAll(people.Select((person, i) => person.Git.DoAsync(folders[i], "push", "--quiet", "origin", "HEAD:" + person.Name))
            .Concat(people.Select(person => person.Git.CloneAsync(owner.Username, "proje"))));

        // Everybody wants the same branch. Whoever is refused pulls and pushes again, as git tells them to.
        await Task.WhenAll(people.Select(async (person, i) =>
        {
            for (var attempt = 1; (await person.Git.RunAsync(folders[i], "push", "--quiet", "origin", "HEAD:main")).ExitCode != 0; attempt++)
            {
                Assert.True(attempt < 30, person.Name + " could not push.");
                await person.Git.DoAsync(folders[i], "pull", "--quiet", "--rebase", "origin", "main");
            }
        }));

        var result = await ownerGit.CloneAsync(owner.Username, "proje");
        var subjects = (await ownerGit.DoAsync(result, "log", "--format=%s")).Split('\n');
        Assert.Equal(names.Append("ortak").Order(StringComparer.Ordinal), subjects.Order(StringComparer.Ordinal));
        var branches = await ownerGit.DoAsync(result, "ls-remote", "--heads", "origin");
        Assert.All(names, name => Assert.Contains("refs/heads/" + name, branches));
        await app.AssertIntactAsync(repo);
    }

    [Fact]
    public async Task One_of_two_simultaneous_pushes_wins()
    {
        var (owner, repo) = await NewRepoAsync();
        var git = Client(owner);
        var first = await git.CloneAsync(owner.Username, "proje");
        await git.CommitAsync(first, "a.txt", "a", "ortak");
        await git.DoAsync(first, "push", "--quiet", "origin", "main");
        var second = await git.CloneAsync(owner.Username, "proje");
        await git.CommitAsync(first, "a.txt", "birinci", "birinci");
        await git.CommitAsync(second, "a.txt", "ikinci", "ikinci");

        var results = await Task.WhenAll(git.RunAsync(first, "push", "origin", "main"), git.RunAsync(second, "push", "origin", "main"));

        var loser = Assert.Single(results, r => r.ExitCode != 0);
        Assert.Contains("rejected", loser.Error);
        await app.AssertIntactAsync(repo);
    }
}
