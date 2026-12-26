using System.Net;
using JustGitNet.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace JustGitNet.Tests;

public class SecurityHeadersTests
{
    [Fact]
    public async Task Hold_for_the_page_that_says_something_went_wrong_too()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.UseSecurityHeaders();
        app.UseExceptionHandler("/error");
        app.MapGet("/error", () => "Olmadı");
        app.MapGet("/bad", string () => throw new InvalidOperationException());
        app.MapGet("/own", (HttpContext context) =>
        {
            context.Response.Headers.ContentSecurityPolicy = "sandbox";
            return "";
        });
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        foreach (var (path, status) in new[] { ("/bad", HttpStatusCode.InternalServerError), ("/error", HttpStatusCode.OK), ("/none", HttpStatusCode.NotFound) })
        {
            var response = await http.GetAsync(path);
            Assert.Equal(status, response.StatusCode);
            Assert.Contains("default-src 'none'", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
            Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal("same-origin", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        }

        Assert.Equal("sandbox", Assert.Single((await http.GetAsync("/own")).Headers.GetValues("Content-Security-Policy")));
    }
}
