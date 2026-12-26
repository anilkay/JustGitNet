using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace JustGitNet.Tests;

public partial class AccessTokenTests(AppFixture app) : IClassFixture<AppFixture>
{
    private const string Password = "parola-12345";
    private const string Page = "/account";

    private static string NewName() => "t" + Guid.NewGuid().ToString("N")[..8];

    private async Task<(User User, Repository Repo)> NewRepoAsync()
    {
        var user = await app.AddUserWithoutTokenAsync(NewName());
        return (user, await app.AddRepoAsync(user, "proje"));
    }

    private async Task<string> NewTokenAsync(User user, string name = "ci", Repository? only = null, TokenRights rights = TokenRights.Write)
    {
        var (result, token) = await app.WithServiceAsync((AccessTokenService tokens) => tokens.CreateAsync(user, name, only?.Id, rights));
        Assert.Equal(OpResult.Ok, result);
        return token!;
    }

    private Task<IReadOnlyList<AccessToken>> ListAsync(User user) =>
        app.WithServiceAsync((AccessTokenService tokens) => tokens.ListAsync(user.Id));

    /// <summary>What git sends first when it is about to push.</summary>
    private async Task<HttpStatusCode> AskAsync(Repository repo, string user, string secret)
    {
        using var http = new HttpClient { BaseAddress = app.BaseAddress };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{secret}")));
        return (await http.GetAsync($"/{repo.Owner.Username}/{repo.Name}.git/info/refs?service=git-receive-pack")).StatusCode;
    }

    [Theory]
    [InlineData("ci\n#9 is merged")]
    [InlineData("ci\u001b[2J")]
    [InlineData("ci\u2028sahte")]
    [InlineData("ci\u202Eters")]
    public async Task A_name_is_one_line_that_shows_what_it_says(string name)
    {
        var (user, _) = await NewRepoAsync();
        var (result, token) = await app.WithServiceAsync((AccessTokenService tokens) => tokens.CreateAsync(user, name));
        Assert.Equal((OpStatus.Invalid, null), (result.Status, token));
    }

    [Fact]
    public async Task Git_accepts_a_token_in_place_of_the_password()
    {
        var (user, _) = await NewRepoAsync();
        using var git = new GitClient(app.BaseAddress, user.Username, await NewTokenAsync(user));

        var work = await git.CloneAsync(user.Username, "proje");
        await git.CommitAsync(work, "oku.txt", "merhaba", "İlk sürüm");
        await git.DoAsync(work, "push", "--quiet", "origin", "main");

        var second = await git.CloneAsync(user.Username, "proje");
        Assert.Equal("merhaba", await File.ReadAllTextAsync(Path.Combine(second, "oku.txt")));
        Assert.InRange(DateTimeOffset.UtcNow - Assert.Single(await ListAsync(user)).LastUsedAt!.Value, TimeSpan.Zero, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Git_does_not_take_the_password()
    {
        var (user, repo) = await NewRepoAsync();
        await NewTokenAsync(user);
        using var http = new HttpClient { BaseAddress = app.BaseAddress };
        async Task<(HttpStatusCode, string)> Ask(string secret)
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user.Username}:{secret}")));
            var response = await http.GetAsync($"/{user.Username}/{repo.Name}.git/info/refs?service=git-upload-pack");
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        var right = await Ask(Password);

        Assert.Equal(HttpStatusCode.Unauthorized, right.Item1);
        Assert.Contains("erişim token'ı", right.Item2);
        Assert.Equal(await Ask("yanlis-parola"), right); // git is no way to find out a password
    }

    [Fact]
    public async Task Token_gives_no_more_than_its_user_has()
    {
        var (_, repo) = await NewRepoAsync();
        var reader = await app.AddUserWithoutTokenAsync(NewName());
        await app.GrantAsync(repo, reader, AccessLevel.Read);
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(repo, reader.Username, await NewTokenAsync(reader)));
    }

    [Fact]
    public async Task Read_only_token_clones_but_does_not_push()
    {
        var (user, repo) = await NewRepoAsync();
        using (var writer = new GitClient(app.BaseAddress, user.Username, await NewTokenAsync(user)))
        {
            var first = await writer.CloneAsync(user.Username, "proje");
            await writer.CommitAsync(first, "oku.txt", "merhaba", "İlk sürüm");
            await writer.DoAsync(first, "push", "--quiet", "origin", "main");
        }

        var token = await NewTokenAsync(user, "agent", rights: TokenRights.Read);
        using var git = new GitClient(app.BaseAddress, user.Username, token);
        var work = await git.CloneAsync(user.Username, "proje");
        Assert.Equal("merhaba", await File.ReadAllTextAsync(Path.Combine(work, "oku.txt")));

        // Both requests of a push are refused: a client may skip the first.
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(repo, user.Username, token));
        using var http = new HttpClient { BaseAddress = app.BaseAddress };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user.Username}:{token}")));
        var push = await http.PostAsync($"/{user.Username}/proje.git/git-receive-pack", new ByteArrayContent([]));
        Assert.Equal(HttpStatusCode.Forbidden, push.StatusCode);
        Assert.Contains("yalnızca okuyabilir", await push.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Page_creates_a_read_only_token_and_says_which_ones_are()
    {
        var (user, repo) = await NewRepoAsync();
        using var browser = await WebClient.LoggedInAsync(app, user.Username);
        async Task<string> Create(string name, string rights) =>
            await WebClient.TextAsync(await browser.PostAsync(Page, "CreateToken", ("name", name), ("rights", rights)));

        await Create("bilgisayar", "write");
        var page = await Create("agent", "read");
        Assert.Contains("class=\"tag\">Okuma ve yorum<", await Create("yorumcu", "comment"));
        Assert.Contains("class=\"tag\">Agent<", await Create("calisan", "agent"));
        await Create("bozuk", "her-sey"); // a value that the page does not offer gives the lesser right

        Assert.Equal([TokenRights.Read, TokenRights.Agent, TokenRights.Comment, TokenRights.Read, TokenRights.Write], (await ListAsync(user)).Select(AccessTokenService.RightsOf));
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(repo, user.Username, TokenPattern().Match(page).Value));
        Assert.Single(Regex.Matches(page, "class=\"tag\">Yalnızca okuma<"));
    }

    [Fact]
    public async Task Token_belongs_to_one_user()
    {
        var (user, repo) = await NewRepoAsync();
        var other = await app.AddUserWithoutTokenAsync(NewName());
        var token = await NewTokenAsync(user);

        Assert.Equal(HttpStatusCode.OK, await AskAsync(repo, user.Username.ToUpperInvariant(), token));
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(repo, other.Username, token));
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(repo, "", token));
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(repo, user.Username, token[..^1]));
    }

    [Fact]
    public async Task Token_does_not_open_the_web_pages()
    {
        var (user, _) = await NewRepoAsync();
        using var browser = new WebClient(app.BaseAddress);
        var response = await browser.TryLoginAsync(user.Username, await NewTokenAsync(user));
        Assert.Contains("Kullanıcı adı veya şifre hatalı.", await WebClient.TextAsync(response));
    }

    [Fact]
    public async Task Token_of_a_deactivated_user_is_refused()
    {
        var (user, repo) = await NewRepoAsync();
        var token = await NewTokenAsync(user);
        await app.WithServiceAsync((AccountService accounts) => accounts.SetActiveAsync(user.Id, false));
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(repo, user.Username, token));
    }

    [Fact]
    public async Task Revoked_token_is_refused_at_once_and_others_go_on()
    {
        var (user, repo) = await NewRepoAsync();
        var lost = await NewTokenAsync(user, "kayıp");
        var kept = await NewTokenAsync(user, "duran");
        var id = (await ListAsync(user)).Single(t => t.Name == "kayıp").Id;
        using var browser = await WebClient.LoggedInAsync(app, user.Username);

        var response = await browser.PostAsync(Page, "RevokeToken", ("id", $"{id}"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(repo, user.Username, lost));
        Assert.Equal(HttpStatusCode.OK, await AskAsync(repo, user.Username, kept));
    }

    [Fact]
    public async Task Nobody_can_revoke_or_see_the_token_of_another()
    {
        var (user, repo) = await NewRepoAsync();
        var token = await NewTokenAsync(user, "gizli-ad");
        var id = Assert.Single(await ListAsync(user)).Id;
        var admin = await app.AddUserWithoutTokenAsync(NewName(), admin: true);
        using var browser = await WebClient.LoggedInAsync(app, admin.Username);

        await browser.PostAsync(Page, "RevokeToken", ("id", $"{id}"));

        Assert.Equal(HttpStatusCode.OK, await AskAsync(repo, user.Username, token));
        Assert.DoesNotContain("gizli-ad", await browser.GetTextAsync(Page));
    }

    [Fact]
    public async Task Own_password_change_keeps_tokens_and_a_reset_removes_them()
    {
        var (user, repo) = await NewRepoAsync();
        var token = await NewTokenAsync(user);

        await app.WithServiceAsync((AccountService accounts) => accounts.ChangePasswordAsync(user.Id, Password, "yeni-parola-1"));
        Assert.Equal(HttpStatusCode.OK, await AskAsync(repo, user.Username, token));

        await app.WithServiceAsync((AccountService accounts) => accounts.ResetPasswordAsync(user.Id, "yeni-parola-2"));
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(repo, user.Username, token));
        Assert.Empty(await ListAsync(user));
    }

    [Fact]
    public async Task Old_password_saved_in_git_does_not_lock_the_web_login()
    {
        var (user, repo) = await NewRepoAsync();
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(repo, user.Username, "eski-parola-1"));
        }

        using var browser = await WebClient.LoggedInAsync(app, user.Username);
        Assert.Equal(HttpStatusCode.OK, await AskAsync(repo, user.Username, await NewTokenAsync(user)));
    }

    [Fact]
    public async Task Locked_web_login_does_not_stop_git()
    {
        var (user, repo) = await NewRepoAsync();
        using var browser = new WebClient(app.BaseAddress);
        for (var i = 0; i < 5; i++)
        {
            await browser.TryLoginAsync(user.Username, "yanlis-parola");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await browser.TryLoginAsync(user.Username, Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await AskAsync(repo, user.Username, await NewTokenAsync(user)));
    }

    [Fact]
    public async Task Page_shows_a_new_token_once()
    {
        var (user, repo) = await NewRepoAsync();
        using var browser = await WebClient.LoggedInAsync(app, user.Username);

        var created = await browser.PostAsync(Page, "CreateToken", ("name", "  iş <b>bilgisayarı</b> "));

        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.True(created.Headers.CacheControl!.NoStore);
        Assert.Contains("iş &lt;b&gt;", await created.Content.ReadAsStringAsync());
        var token = TokenPattern().Match(await WebClient.TextAsync(created)).Value;
        Assert.Equal(HttpStatusCode.OK, await AskAsync(repo, user.Username, token));

        var later = await browser.GetTextAsync(Page);
        Assert.Contains("iş <b>bilgisayarı</b>", later);
        Assert.DoesNotContain(token, later);
        Assert.DoesNotContain("jgn_", Assert.Single(await ListAsync(user)).Hash);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("x51")]
    public async Task Token_needs_a_short_name(string name)
    {
        name = name.Replace("x51", new string('x', 51));
        var (user, _) = await NewRepoAsync();
        using var browser = await WebClient.LoggedInAsync(app, user.Username);

        var response = await browser.PostAsync(Page, "CreateToken", ("name", name));

        Assert.Contains("1-50 karakter", await WebClient.TextAsync(response));
        Assert.Empty(await ListAsync(user));
    }

    [Fact]
    public async Task Repository_token_opens_that_repository_only()
    {
        var (user, repo) = await NewRepoAsync();
        var second = await app.AddRepoAsync(user, "ikinci");
        var token = await NewTokenAsync(user, only: repo);
        using var git = new GitClient(app.BaseAddress, user.Username, token);

        var work = await git.CloneAsync(user.Username, "proje");
        await git.CommitAsync(work, "oku.txt", "merhaba", "İlk sürüm");
        await git.DoAsync(work, "push", "--quiet", "origin", "main");

        Assert.NotEqual(0, (await git.RunAsync(work, "ls-remote", git.UrlOf(user.Username, "ikinci"))).ExitCode);
        Assert.NotEqual(0, (await git.RunAsync(work, "push", git.UrlOf(user.Username, "ikinci"), "main")).ExitCode);
        Assert.Equal(HttpStatusCode.NotFound, await AskAsync(second, user.Username, token));
        Assert.Equal(HttpStatusCode.OK, await AskAsync(second, user.Username, await NewTokenAsync(user)));
    }

    [Fact]
    public async Task Repository_token_gives_no_more_than_its_user_has()
    {
        var (_, repo) = await NewRepoAsync();
        var member = await app.AddUserWithoutTokenAsync(NewName());
        await app.GrantAsync(repo, member, AccessLevel.Read);
        var token = await NewTokenAsync(member, only: repo);
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(repo, member.Username, token));

        await app.WithServiceAsync((AppDbContext db) => db.RepositoryAccess.Where(a => a.UserId == member.Id).ExecuteDeleteAsync());
        Assert.Equal(HttpStatusCode.NotFound, await AskAsync(repo, member.Username, token));
    }

    [Fact]
    public async Task Repository_token_goes_with_its_repository()
    {
        var (user, repo) = await NewRepoAsync();
        var second = await app.AddRepoAsync(user, "ikinci");
        var token = await NewTokenAsync(user, only: repo);

        await app.WithServiceAsync((RepoService repos) => repos.DeleteAsync(user, repo.Id, $"{user.Username}/proje"));

        // It must not turn into a token for everything.
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(second, user.Username, token));
        Assert.Empty(await ListAsync(user));
    }

    [Fact]
    public async Task Page_creates_repository_tokens_for_visible_repositories_only()
    {
        var (user, repo) = await NewRepoAsync();
        var (stranger, hidden) = await NewRepoAsync();
        using var browser = await WebClient.LoggedInAsync(app, user.Username);
        Assert.DoesNotContain(stranger.Username, await browser.GetTextAsync(Page));

        foreach (var wrong in new[] { $"{hidden.Id}", "999999", "abc" })
        {
            var refused = await browser.PostAsync(Page, "CreateToken", ("name", "ci"), ("repo", wrong));
            Assert.DoesNotMatch(TokenPattern(), await WebClient.TextAsync(refused));
        }

        Assert.Empty(await ListAsync(user));
        var created = await browser.PostAsync(Page, "CreateToken", ("name", "ci"), ("repo", $"{repo.Id}"));
        Assert.Matches(TokenPattern(), await WebClient.TextAsync(created));
        Assert.Equal(repo.Id, Assert.Single(await ListAsync(user)).RepositoryId);
        Assert.Contains($"<span class=\"tag\">{user.Username}/proje</span>", await browser.GetTextAsync(Page));
    }

    [Fact]
    public async Task Number_of_tokens_is_limited()
    {
        var (user, _) = await NewRepoAsync();
        for (var i = 0; i < AccessTokenService.MaxPerUser; i++)
        {
            await NewTokenAsync(user, $"no{i}");
        }

        var (result, token) = await app.WithServiceAsync((AccessTokenService tokens) => tokens.CreateAsync(user, "fazla"));

        Assert.Equal(OpStatus.Invalid, result.Status);
        Assert.Null(token);
    }

    [Fact]
    public async Task Database_of_the_first_version_is_upgraded_with_its_data()
    {
        var old = new AppFixture();
        try
        {
            await old.InitializeAsync();
            await old.WithServiceAsync(async (AppDbContext db) =>
            {
                await db.GetService<IMigrator>().MigrateAsync("Initial");
                return await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO Users (Username, PasswordHash, SecurityStamp, IsAdmin, IsActive, CreatedAt) VALUES ('eski', 'x', 'y', 1, 1, 0)");
            });

            await Startup.InitializeAsync(old.Services);

            var user = await old.WithServiceAsync((AppDbContext db) => db.Users.SingleAsync());
            Assert.Equal("eski", user.Username);
            var (result, _) = await old.WithServiceAsync((AccessTokenService tokens) => tokens.CreateAsync(user, "ci"));
            Assert.Equal(OpResult.Ok, result);
        }
        finally
        {
            await old.DisposeAsync();
        }
    }

    [GeneratedRegex("jgn_[A-Za-z0-9]{40}")]
    private static partial Regex TokenPattern();
}
