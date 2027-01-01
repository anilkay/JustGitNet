using System.Net;
using JustGitNet.Data;

namespace JustGitNet.Tests;

/// <summary>One repository with some history, looked at by several tests.</summary>
public sealed class HistoryApp : AppFixture
{
    public Repository Repo { get; private set; } = null!;

    public WebClient Browser { get; private set; } = null!;

    public string Tip { get; private set; } = null!;

    public string MarkupCommit { get; private set; } = null!;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        var owner = await AddUserAsync("ali");
        Repo = await AddRepoAsync(owner, "proje");
        await AddRepoAsync(owner, "bos");
        await AddRuleAsync(Repo, "main");
        Browser = await WebClient.LoggedInAsync(this, "ali");

        using var git = new GitClient(BaseAddress, "ali", TokenOf("ali"));
        var work = await git.CloneAsync("ali", "proje");
        await git.DoAsync(work, "config", "user.name", "Ayşe Öğüt");
        await git.CommitAsync(work, "a.txt", "1", "Şifre değiştirme düzeltildi");
        await git.DoAsync(work, "branch", "özellik/şifre");
        await git.DoAsync(work, "switch", "--quiet", "-c", "dev");
        await git.DoAsync(work, "config", "user.name", "A&B \"x\" C");
        await git.CommitAsync(work, "a.txt", "<b>kalın</b>", "<script>alert(1)</script>");
        MarkupCommit = await git.DoAsync(work, "rev-parse", "HEAD");
        await git.DoAsync(work, "switch", "--quiet", "main");
        var commits = string.Concat(Enumerable.Range(1, 60).Select(i =>
            $"commit refs/heads/uzun\ncommitter x <x@example.com> {1_700_000_000 + i} +0000\ndata {$"commit {i:00}".Length}\ncommit {i:00}\n\n"));
        Assert.Equal(0, (await git.RunWithInputAsync(work, commits, "fast-import", "--quiet")).ExitCode);
        await git.DoAsync(work, "push", "--quiet", "origin", "--all");
        Tip = await git.DoAsync(work, "rev-parse", "main");
    }

    public override Task DisposeAsync()
    {
        Browser.Dispose();
        return base.DisposeAsync();
    }
}

public class RepoPagesTests(HistoryApp app) : IClassFixture<HistoryApp>
{
    [Fact]
    public async Task History_of_the_default_branch_is_shown()
    {
        var html = await app.Browser.GetTextAsync("/ali/proje");

        Assert.Contains("Şifre değiştirme düzeltildi", html);
        Assert.Contains("Ayşe Öğüt", html);
        Assert.Contains("az önce", html);
        Assert.Contains(app.Tip[..7], html);
        Assert.Contains($"data-copy=\"{app.Tip}\"", html);
        Assert.Contains($"{app.BaseAddress}ali/proje.git", html);
        Assert.Contains("Branch'ler (4)", html);
        Assert.DoesNotContain("alert(1)", html);
    }

    [Fact]
    public async Task Names_in_the_address_ignore_case()
    {
        Assert.Contains("ali/proje.git", await app.Browser.GetTextAsync("/ALI/Proje"));
    }

    [Fact]
    public async Task Text_from_commits_is_never_markup()
    {
        var response = await app.Browser.GetAsync("/ali/proje?branch=dev");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
        Assert.DoesNotContain("<script>alert", html);
        Assert.Contains("A&amp;B &quot;x&quot; C", html);
        Assert.DoesNotContain("<script>alert", await (await app.Browser.GetAsync("/ali/proje/branches")).Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/ali/proje?branch=yok")]
    [InlineData("/ali/proje?branch=--all")]
    [InlineData("/ali/proje?branch=main~1")]
    [InlineData("/ali/yok")]
    [InlineData("/yok/proje")]
    [InlineData("/ali/yok/branches")]
    [InlineData("/ali/proje/commit/main")]
    [InlineData("/ali/proje/commit/0000000000000000000000000000000000000000")]
    public async Task What_does_not_exist_is_not_found(string path) =>
        Assert.Equal(HttpStatusCode.NotFound, (await app.Browser.GetAsync(path)).StatusCode);

    [Fact]
    public async Task Strangers_cannot_tell_that_it_exists()
    {
        await app.AddUserAsync("yabanci");
        using var browser = await WebClient.LoggedInAsync(app, "yabanci");
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/ali/proje")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/ali/proje/branches")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/ali/proje/commit/" + app.Tip)).StatusCode);

        using var visitor = new WebClient(app.BaseAddress);
        Assert.StartsWith("/login", (await visitor.GetAsync("/ali/proje")).Headers.Location!.PathAndQuery);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("99999999999999999999")]
    public async Task Unreadable_page_number_means_the_first_page(string page) =>
        Assert.Contains("commit 60", await app.Browser.GetTextAsync("/ali/proje?branch=uzun&page=" + page));

    [Fact]
    public async Task Pages_link_to_each_other()
    {
        var first = await app.Browser.GetTextAsync("/ali/proje?branch=uzun");
        Assert.Contains("/ali/proje?branch=uzun&page=2", first);
        Assert.Contains("commit 11", first);
        Assert.Equal(50, first.Split("class=\"graph\"").Length - 1);
        Assert.DoesNotContain("style=", first); // The page's own security policy would ignore it.
        Assert.DoesNotContain("commit 10", first);

        var second = await app.Browser.GetTextAsync("/ali/proje?branch=uzun&page=2");
        Assert.Contains("commit 10", second);
        Assert.Contains("href=\"/ali/proje?branch=uzun\"", second);
        Assert.DoesNotContain("page=3", second);

        var beyond = await app.Browser.GetTextAsync("/ali/proje?branch=uzun&page=999999999");
        Assert.Contains("Bu sayfada commit yok", beyond);
        Assert.Contains("href=\"/ali/proje?branch=uzun\"", beyond);
    }

    [Fact]
    public async Task Theme_is_chosen_before_the_page_is_drawn()
    {
        var html = await app.Browser.GetTextAsync("/ali/proje");
        Assert.Contains("data-theme-toggle", html);
        var script = html[html.IndexOf("/js/theme.js", StringComparison.Ordinal)..];
        Assert.DoesNotContain("defer", script[..script.IndexOf('>')]);
        Assert.Equal(HttpStatusCode.OK, (await app.Browser.GetAsync("/js/theme.js")).StatusCode);
    }

    [Fact]
    public async Task Commit_opens_from_the_history()
    {
        var address = "/ali/proje/commit/" + app.Tip;
        Assert.Contains($"href=\"{address}\"", await app.Browser.GetTextAsync("/ali/proje"));

        var html = await app.Browser.GetTextAsync(address);
        Assert.Contains("Şifre değiştirme düzeltildi", html);
        Assert.Contains("Ayşe Öğüt", html);
        Assert.Contains("a.txt", html);
        Assert.Contains("1 dosya değişti", html);
        Assert.DoesNotContain("style=", html);
    }

    [Fact]
    public async Task Changed_text_is_never_markup()
    {
        var html = await (await app.Browser.GetAsync("/ali/proje/commit/" + app.MarkupCommit)).Content.ReadAsStringAsync();
        Assert.Contains("&lt;b&gt;kalın&lt;/b&gt;", html);
        Assert.DoesNotContain("<b>kalın", html);
        Assert.DoesNotContain("<script>alert", html);
    }

    [Fact]
    public async Task Branches_are_listed_with_their_rules()
    {
        var html = await app.Browser.GetTextAsync("/ali/proje/branches");
        var rows = html.Split("<li>").Skip(1).ToArray();

        Assert.Equal(4, rows.Length);
        Assert.Contains(">main<", rows[0]);
        Assert.Contains("varsayılan", rows[0]);
        Assert.Contains("kurallı", rows[0]);
        Assert.All(rows.Skip(1), row => Assert.DoesNotContain("kurallı", row));
        Assert.Contains("Şifre değiştirme düzeltildi", rows.Single(r => r.Contains(">özellik/şifre<")));
        Assert.Equal(HttpStatusCode.OK, (await app.Browser.GetAsync("/ali/proje?branch=" + Uri.EscapeDataString("özellik/şifre"))).StatusCode);
        Assert.Contains("?branch=" + Uri.EscapeDataString("özellik/şifre"), html);
    }

    [Fact]
    public async Task Empty_repository_explains_the_first_push()
    {
        var html = await app.Browser.GetTextAsync("/ali/bos");
        Assert.Contains($"git clone {app.BaseAddress}ali/bos.git", html);
        Assert.Contains("git push -u origin main", html);
        Assert.Equal(HttpStatusCode.OK, (await app.Browser.GetAsync("/ali/bos/branches")).StatusCode);
    }
}

public sealed class PublicUrlApp : AppFixture
{
    public PublicUrlApp() => With("JustGitNet:PublicUrl", "https://git.example.com/");
}

public class PublicUrlTests(PublicUrlApp app) : IClassFixture<PublicUrlApp>
{
    [Fact]
    public async Task Clone_address_starts_with_the_public_url()
    {
        await app.AddRepoAsync(await app.AddUserAsync("ali"), "proje");
        using var browser = await WebClient.LoggedInAsync(app, "ali");
        Assert.Contains("https://git.example.com/ali/proje.git", await browser.GetTextAsync("/ali/proje"));
    }

    /// <summary>The proxy may not say that the visitor came over HTTPS, or may not be believed.</summary>
    [Theory]
    [InlineData("git.example.com", true)]
    [InlineData("GIT.example.com", true)]
    [InlineData("git.example.com:8080", false)]
    [InlineData("localhost", false)] // Straight to the server, where a browser would not send such a cookie back.
    public async Task Cookies_for_the_public_address_are_for_https_only(string host, bool secure)
    {
        var name = $"cerez{host.Length}{host[0]}{(int)host[0]}".ToLowerInvariant();
        await app.AddUserAsync(name);
        using var http = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { BaseAddress = app.BaseAddress };
        http.DefaultRequestHeaders.Host = host;
        var form = await http.GetAsync("/login");
        var formCookie = form.Headers.GetValues("Set-Cookie").First();
        var token = System.Text.RegularExpressions.Regex.Match(
            await form.Content.ReadAsStringAsync(), "__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        using var post = new HttpRequestMessage(HttpMethod.Post, "/login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["Username"] = name, ["Password"] = "parola-12345", ["__RequestVerificationToken"] = token }),
        };
        post.Headers.Add("Cookie", formCookie.Split(';')[0]);

        var response = await http.SendAsync(post);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var session = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("justgitnet="));
        Assert.Equal((secure, secure), (formCookie.Contains("; secure", StringComparison.OrdinalIgnoreCase), session.Contains("; secure", StringComparison.OrdinalIgnoreCase)));
    }
}
