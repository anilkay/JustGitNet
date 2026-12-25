using System.Net;
using System.Text.RegularExpressions;

namespace JustGitNet.Tests;

/// <summary>A browser as far as the server can tell: keeps cookies and sends forms with their token.</summary>
public sealed partial class WebClient : IDisposable
{
    private readonly HttpClient _http;

    public WebClient(Uri baseAddress) =>
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = Cookies })
        {
            BaseAddress = baseAddress,
        };

    public CookieContainer Cookies { get; } = new();

    public static async Task<WebClient> LoggedInAsync(AppFixture app, string user, string password = "parola-12345")
    {
        var client = new WebClient(app.BaseAddress);
        await client.LoginAsync(user, password);
        return client;
    }

    public async Task LoginAsync(string user, string password)
    {
        var response = await TryLoginAsync(user, password);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    public Task<HttpResponseMessage> TryLoginAsync(string user, string password, string query = "") =>
        PostAsync("/login" + query, "", ("Username", user), ("Password", password));

    public async Task<HttpResponseMessage> GetAsync(string path) => await CheckFormsAsync(await _http.GetAsync(path));

    /// <summary>PostAsync brings its own token, so a page whose form lacks one would go unnoticed. A browser could not send it.</summary>
    private static async Task<HttpResponseMessage> CheckFormsAsync(HttpResponseMessage response)
    {
        if (response.Content.Headers.ContentType?.MediaType == "text/html")
        {
            foreach (Match form in FormPattern().Matches(await response.Content.ReadAsStringAsync()))
            {
                Assert.True(TokenPattern().IsMatch(form.Value), $"A form without a token: {form.Value}");
            }
        }

        return response;
    }

    public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request) => _http.SendAsync(request);

    /// <summary>The page as a reader sees its text: entities decoded.</summary>
    public async Task<string> GetTextAsync(string path)
    {
        var response = await GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await TextAsync(response);
    }

    public static async Task<string> TextAsync(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    public async Task<HttpResponseMessage> PostAsync(string path, string handler, params (string Key, string Value)[] form)
    {
        // Tokens belong to the session, not to a page, so one can come from any page the user may open.
        // This also lets tests post to pages the user is not allowed to see.
        var source = path.StartsWith("/login", StringComparison.Ordinal) ? "/login" : "/account";
        var html = await (await GetAsync(source)).Content.ReadAsStringAsync();
        var token = TokenPattern().Match(html).Groups[1].Value;

        var separator = path.Contains('?') ? '&' : '?';
        var url = handler.Length == 0 ? path : $"{path}{separator}handler={handler}";
        var fields = form.Select(f => KeyValuePair.Create(f.Key, f.Value))
            .Append(KeyValuePair.Create("__RequestVerificationToken", token));
        return await CheckFormsAsync(await _http.PostAsync(url, new FormUrlEncodedContent(fields)));
    }

    public void Dispose() => _http.Dispose();

    [GeneratedRegex("<form[^>]*method=\"post\".*?</form>", RegexOptions.Singleline)]
    private static partial Regex FormPattern();

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
