using System.Net;
using JustGitNet.Accounts;

namespace JustGitNet.Tests;

public class WebLoginTests(AppFixture app) : IClassFixture<AppFixture>
{
    private const string Password = "parola-12345";

    private WebClient Browser() => new(app.BaseAddress);

    [Fact]
    public async Task Home_needs_a_login_and_returns_to_it()
    {
        await app.AddUserAsync("ana");
        using var browser = Browser();

        var redirect = await browser.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        Assert.Equal("/login?ReturnUrl=%2F", redirect.Headers.Location!.PathAndQuery);

        var login = await browser.TryLoginAsync("ana", Password, "?ReturnUrl=%2Faccount");
        Assert.Equal("/account", login.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/")).StatusCode);
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    public async Task Login_never_redirects_to_another_site(string target)
    {
        var name = "hedef" + Guid.NewGuid().ToString("N")[..8];
        await app.AddUserAsync(name);
        using var browser = Browser();

        var login = await browser.TryLoginAsync(name, Password, "?ReturnUrl=" + Uri.EscapeDataString(target));

        Assert.Equal("/", login.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Failures_are_explained_and_limited()
    {
        await app.AddUserAsync("deneyen");
        using var browser = Browser();
        for (var i = 0; i < 5; i++)
        {
            var failed = await browser.TryLoginAsync("deneyen", "yanlis-parola");
            Assert.Contains("Kullanıcı adı veya şifre hatalı.", await WebClient.TextAsync(failed));
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await browser.TryLoginAsync("deneyen", Password)).StatusCode);
    }

    [Theory]
    [InlineData("turkce", "şifreğüİı123")]
    [InlineData("nokta", "iki:nokta:var")]
    public async Task Password_may_contain_any_character(string name, string password)
    {
        await app.AddUserAsync(name, password);
        using var browser = await WebClient.LoggedInAsync(app, name, password);
    }

    [Fact]
    public async Task Empty_login_form_is_an_ordinary_failure()
    {
        using var browser = Browser();
        var failed = await browser.TryLoginAsync("", "");
        Assert.Contains("Kullanıcı adı veya şifre hatalı.", await WebClient.TextAsync(failed));
    }

    [Fact]
    public async Task Changing_the_password_ends_other_sessions_only()
    {
        await app.AddUserAsync("cift");
        using var here = await WebClient.LoggedInAsync(app, "cift");
        using var elsewhere = await WebClient.LoggedInAsync(app, "cift");

        var wrong = await here.PostAsync("/account", "",
            ("Current", "yanlis-parola"), ("Next", "yeni-parola-1"), ("Confirm", "yeni-parola-1"));
        Assert.Contains("Mevcut şifre hatalı.", await WebClient.TextAsync(wrong));
        var different = await here.PostAsync("/account", "",
            ("Current", Password), ("Next", "yeni-parola-1"), ("Confirm", "yeni-parola-2"));
        Assert.Contains("Yeni şifreler aynı değil.", await WebClient.TextAsync(different));
        Assert.Equal(HttpStatusCode.OK, (await elsewhere.GetAsync("/")).StatusCode);

        var changed = await here.PostAsync("/account", "",
            ("Current", Password), ("Next", "yeni-parola-1"), ("Confirm", "yeni-parola-1"));
        Assert.Equal(HttpStatusCode.Redirect, changed.StatusCode);

        Assert.Contains("Şifreniz değiştirildi.", await here.GetTextAsync("/account"));
        Assert.StartsWith("/login", (await elsewhere.GetAsync("/")).Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task Deactivation_ends_the_session()
    {
        var user = await app.AddUserAsync("kapanan");
        using var browser = await WebClient.LoggedInAsync(app, "kapanan");

        await app.WithServiceAsync((AccountService a) => a.SetActiveAsync(user.Id, false));

        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Logout_ends_the_session()
    {
        await app.AddUserAsync("cikan");
        using var browser = await WebClient.LoggedInAsync(app, "cikan");

        Assert.Equal("/login", (await browser.PostAsync("/logout", "")).Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Post_without_token_is_refused()
    {
        using var browser = Browser();
        var response = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/login")
        {
            Content = new FormUrlEncodedContent([KeyValuePair.Create("Username", "ali")]),
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("http", false)]
    [InlineData("https", true)]
    public async Task Session_cookie_is_protected(string scheme, bool secure)
    {
        await app.AddUserAsync("cerez-" + scheme);
        using var http = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { BaseAddress = app.BaseAddress };
        http.DefaultRequestHeaders.Add("X-Forwarded-Proto", scheme);
        var form = await http.GetAsync("/login");
        var token = System.Text.RegularExpressions.Regex.Match(
            await form.Content.ReadAsStringAsync(), "__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        var post = new HttpRequestMessage(HttpMethod.Post, "/login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Username"] = "cerez-" + scheme, ["Password"] = Password, ["__RequestVerificationToken"] = token,
            }),
        };
        post.Headers.Add("Cookie", form.Headers.GetValues("Set-Cookie").First().Split(';')[0]);

        var response = await http.SendAsync(post);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("justgitnet=")).ToLowerInvariant();
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=lax", cookie);
        Assert.Equal(secure, cookie.Contains("; secure"));
    }

    [Fact]
    public async Task Visitors_behind_one_proxy_have_separate_limits()
    {
        await app.AddUserAsync("ortak");
        async Task<HttpStatusCode> Login(string address, string password, string? claimed = null)
        {
            using var browser = Browser();
            var html = await (await browser.GetAsync("/login")).Content.ReadAsStringAsync();
            var token = System.Text.RegularExpressions.Regex.Match(html, "__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
            var request = new HttpRequestMessage(HttpMethod.Post, "/login")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["Username"] = "ortak", ["Password"] = password, ["__RequestVerificationToken"] = token,
                }),
            };
            request.Headers.Add("X-Forwarded-For", address);
            if (claimed is not null)
            {
                request.Headers.Add("CF-Connecting-IP", claimed);
            }

            return (await browser.SendAsync(request)).StatusCode;
        }

        for (var i = 0; i < 5; i++)
        {
            await Login("203.0.113.7", "yanlis-parola");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await Login("203.0.113.7", Password));
        Assert.Equal(HttpStatusCode.Redirect, await Login("203.0.113.8", Password));

        // The proxy names a visitor on the local network, who names somebody else each time.
        for (var i = 1; i <= 5; i++)
        {
            await Login("192.168.1.77", "yanlis-parola", claimed: $"203.0.113.{100 + i}");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await Login("192.168.1.77", Password, claimed: "203.0.113.106"));
    }

    [Fact]
    public async Task Health_needs_no_login()
    {
        using var browser = Browser();
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public async Task Unknown_page_shows_a_turkish_404()
    {
        await app.AddUserAsync("kaybolan");
        using var browser = await WebClient.LoggedInAsync(app, "kaybolan");

        var response = await browser.GetAsync("/a/b/c/d");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("Sayfa bulunamadı", await WebClient.TextAsync(response));
    }

    [Fact]
    public async Task Pages_forbid_foreign_scripts_and_framing()
    {
        using var browser = Browser();
        var policy = Assert.Single((await browser.GetAsync("/login")).Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("default-src 'none'", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.DoesNotContain("unsafe", policy);
    }
}

public class FirstRunTests(AppFixture app) : IClassFixture<AppFixture>
{
    [Fact]
    public async Task Login_page_explains_how_to_create_the_first_admin()
    {
        using var browser = new WebClient(app.BaseAddress);
        Assert.Contains("JustGitNet admin create", await browser.GetTextAsync("/login"));

        await app.AddUserAsync("ilk", admin: true);
        Assert.DoesNotContain("JustGitNet admin create", await browser.GetTextAsync("/login"));
    }
}
