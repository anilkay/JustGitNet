using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Tests;

public sealed class StatusTests(AppFixture app) : IClassFixture<AppFixture>, IDisposable
{
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = app.BaseAddress };

    public void Dispose() => _http.Dispose();

    private async Task<(Repository Repo, string Commit)> PrepareAsync(string owner)
    {
        var user = await app.AddUserAsync(owner);
        var repo = await app.AddRepoAsync(user, "proje");
        using var git = new GitClient(app.BaseAddress, owner, app.TokenOf(owner));
        var work = await git.CloneAsync(owner, "proje");
        await git.CommitAsync(work, "a.txt", "1\n", "ilk");
        await git.DoAsync(work, "push", "-q", "origin", "main");
        return (repo, await git.DoAsync(work, "rev-parse", "HEAD"));
    }

    private async Task<(HttpStatusCode Status, JsonNode Body)> SendAsync(string address, string? token, object body, string scheme = "Bearer")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v3/repos/" + address)
        {
            Content = new StringContent(body as string ?? JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue(scheme, token);
        using var response = await _http.SendAsync(request);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync())!);
    }

    private static async Task<string> ReadAsync(WebClient web, string page) =>
        WebUtility.HtmlDecode(await (await web.GetAsync(page)).Content.ReadAsStringAsync());

    [Fact]
    public async Task A_result_is_shown_with_its_commit_and_a_later_one_takes_its_place()
    {
        var (repo, commit) = await PrepareAsync("ci");
        var token = app.TokenOf("ci");
        using var web = await WebClient.LoggedInAsync(app, "ci");
        var page = $"/ci/proje/commit/{commit}";
        Assert.DoesNotContain("check-mark", await ReadAsync(web, page));

        var (status, body) = await SendAsync($"ci/proje/statuses/{commit}", token, new { state = "pending", context = "derleme", description = "Başladı\nşimdi" });
        Assert.Equal((HttpStatusCode.Created, "pending"), (status, body["state"]!.GetValue<string>()));
        Assert.Contains("1 kontrolden 1 tanesi sürüyor", await ReadAsync(web, page));

        // As older programs write it.
        (status, _) = await SendAsync($"ci/proje/statuses/{commit}", token, new { state = "success", context = "derleme", target_url = "https://ci.example.com/7?a=1&b=2" }, scheme: "token");
        Assert.Equal(HttpStatusCode.Created, status);
        var html = await ReadAsync(web, page);
        Assert.Contains("1 kontrolün hepsi geçti", html);
        Assert.Contains("href=\"https://ci.example.com/7?a=1&b=2\"", html);
        Assert.DoesNotContain("Başladı", html);

        await SendAsync($"ci/proje/statuses/{commit}", token, new { state = "error", context = "testler", description = "<b>3 test</b> kaldı" });
        html = await (await web.GetAsync(page)).Content.ReadAsStringAsync();
        Assert.Contains("&lt;b&gt;3 test", html);
        Assert.Contains("2 kontrolden 1 tanesi başarısız", WebUtility.HtmlDecode(html));
        Assert.Contains("aria-label=\"Başarısız\"", await ReadAsync(web, "/ci/proje"));
        Assert.Equal(2, await app.WithServiceAsync((AppDbContext db) => db.CommitChecks.CountAsync(c => c.RepositoryId == repo.Id)));

        // They go with the repository.
        await web.PostAsync("/ci/proje/settings", "Delete", ("confirmation", "ci/proje"));
        Assert.Equal(0, await app.WithServiceAsync((AppDbContext db) => db.CommitChecks.CountAsync(c => c.RepositoryId == repo.Id)));
    }

    [Fact]
    public async Task Only_a_token_that_may_write_gets_in()
    {
        var (repo, commit) = await PrepareAsync("cikapi");
        var address = $"cikapi/proje/statuses/{commit}";
        var good = new { state = "success" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(address, null, good)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(address, "jgn" + "_yanlis", good)).Status);

        await app.AddUserAsync("cikapiyabanci");
        var (status, hidden) = await SendAsync(address, app.TokenOf("cikapiyabanci"), good);
        var (_, missing) = await SendAsync($"cikapi/yok/statuses/{commit}", app.TokenOf("cikapiyabanci"), good);
        Assert.Equal((HttpStatusCode.NotFound, missing.ToJsonString()), (status, hidden.ToJsonString()));

        await app.GrantAsync(repo, await app.AddUserAsync("cikapiokur"), AccessLevel.Read);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(address, app.TokenOf("cikapiokur"), good)).Status);

        var owner = await app.WithServiceAsync((AppDbContext db) => db.Users.SingleAsync(u => u.Username == "cikapi"));
        var other = await app.AddRepoAsync(owner, "baska");
        async Task<string> TokenAsync(int? repoId, TokenRights rights) => (await app.WithServiceAsync((AccessTokenService tokens) => tokens.CreateAsync(owner, $"t{repoId}{rights}", repoId, rights))).Token!;
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(address, await TokenAsync(repo.Id, TokenRights.Read), good)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(address, await TokenAsync(repo.Id, TokenRights.Agent), good)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(address, await TokenAsync(other.Id, TokenRights.Write), good)).Status);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(address, await TokenAsync(repo.Id, TokenRights.Write), good)).Status);

        // The session of a browser is none: otherwise any page could send this for somebody who is logged in.
        using var web = await WebClient.LoggedInAsync(app, "cikapi");
        Assert.Equal(HttpStatusCode.Unauthorized, (await web.PostAsync("/api/v3/repos/" + address, "", ("state", "success"))).StatusCode);
    }

    [Fact]
    public async Task What_makes_no_sense_is_refused()
    {
        var (_, commit) = await PrepareAsync("cihata");
        var token = app.TokenOf("cihata");
        async Task AssertAsync(HttpStatusCode expected, object body, string? id = null) =>
            Assert.Equal(expected, (await SendAsync($"cihata/proje/statuses/{id ?? commit}", token, body)).Status);

        await AssertAsync(HttpStatusCode.BadRequest, "{");
        await AssertAsync(HttpStatusCode.BadRequest, "[1]");
        await AssertAsync(HttpStatusCode.RequestEntityTooLarge, new { state = "success", description = new string('a', 20_000) });
        await AssertAsync(HttpStatusCode.UnprocessableEntity, new { state = "bitti" });
        await AssertAsync(HttpStatusCode.UnprocessableEntity, new { state = 1 });
        await AssertAsync(HttpStatusCode.UnprocessableEntity, new { state = "success", target_url = "javascript:alert(1)" });
        await AssertAsync(HttpStatusCode.UnprocessableEntity, new { state = "success", context = new string('a', CheckService.MaxNameLength + 1) });
        await AssertAsync(HttpStatusCode.NotFound, new { state = "success" }, new string('0', 40));
        await AssertAsync(HttpStatusCode.NotFound, new { state = "success" }, commit[..10]);
        await AssertAsync(HttpStatusCode.NotFound, new { state = "success" }, "main");
        await AssertAsync(HttpStatusCode.Created, new { state = "success", description = new string('ş', 2000) });
        var text = await app.WithServiceAsync((AppDbContext db) => db.CommitChecks.Where(c => c.CommitId == commit).Select(c => c.Text).SingleAsync());
        Assert.Equal(new string('ş', CheckService.MaxTextLength - 1) + "…", text);
    }

    [Fact]
    public async Task A_commit_has_a_limited_number_of_them()
    {
        var (repo, commit) = await PrepareAsync("cicok");
        await app.WithServiceAsync(async (AppDbContext db) =>
        {
            db.AddRange(Enumerable.Range(0, CheckService.MaxPerCommit).Select(i => new CommitCheck { RepositoryId = repo.Id, CommitId = commit, Name = $"k{i}", UserId = repo.OwnerId }));
            return await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync($"cicok/proje/statuses/{commit}", app.TokenOf("cicok"), new { state = "success", context = "bir tane daha" })).Status);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync($"cicok/proje/statuses/{commit}", app.TokenOf("cicok"), new { state = "failure", context = "k7" })).Status);
    }
}
