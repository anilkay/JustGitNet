using System.Net;
using System.Text.RegularExpressions;
using JustGitNet.Git;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

public sealed class CoAuthorTests(AppFixture app) : IClassFixture<AppFixture>
{
    private const string Robot = "Claude Opus <noreply@robot.example>";

    private static string Plain(string html) => Regex.Replace(Regex.Replace(html, "<[^>]+>", " "), @"\s+", " ");

    [Theory]
    [InlineData("Claude Opus <a@example.com>", "Claude Opus")]
    [InlineData("  Ayşe Yılmaz   <a@example.com>  ", "Ayşe Yılmaz")]
    [InlineData("<ayse@example.com>", "ayse")]
    [InlineData("Yalnızca Ad", "Yalnızca Ad")]
    [InlineData("A <a@example.com>\u0001a <b@example.com>\u0001B <b@example.com>", "A|B")]
    [InlineData("Yazar <y@example.com>\u0001B <b@example.com>", "B")]
    [InlineData("\u0001 \u0001<>\u0001<@>", "")]
    public void Names_are_read_once_and_without_the_author(string field, string expected) =>
        Assert.Equal(expected, string.Join('|', CoAuthors.Parse(field, "Yazar")));

    [Fact]
    public void Many_are_cut_and_a_name_that_is_not_whole_is_left_out()
    {
        var names = CoAuthors.Parse(string.Concat(Enumerable.Range(0, 100).Select(i => $"kişi{i} <{i}@example.com>\u0001")), "Yazar");
        Assert.Equal(CoAuthors.Max, names.Count);
        Assert.Equal(["A"], CoAuthors.Parse("A <a@example.com>\u0001B <b@exam", "Yazar"));
    }

    [Fact]
    public async Task Are_shown_wherever_the_author_is()
    {
        var user = await app.AddUserAsync("yanyazar");
        await app.AddRepoAsync(user, "proje");
        using var git = new GitClient(app.BaseAddress, "yanyazar", app.TokenOf("yanyazar"));
        var work = await git.CloneAsync("yanyazar", "proje");
        await git.CommitAsync(work, "a.txt", "1\n", $"Birlikte\n\nBir açıklama.\n\nCo-Authored-By: {Robot}\nco-authored-by: <b>Ali</b> <ali@example.com>");
        await git.DoAsync(work, "push", "-q", "origin", "main");
        var id = (await git.RunAsync(work, "rev-parse", "HEAD")).Output.Trim();
        await git.CommitAsync(work, "a.txt", "2\n", "Yalnız\n\nCo-authored-by: buradaki bir satır yazıdır,\nimza değildir, çünkü ardından\nyazı sürüyor.\n\nSon.");
        await git.DoAsync(work, "push", "-q", "origin", "main");
        using var web = await WebClient.LoggedInAsync(app, "yanyazar");

        foreach (var page in new[] { "", $"/commit/{id}", "/search?q=Birlikte", $"/files/a.txt?commit={id}&line=1", $"/cherry-pick/{id}" })
        {
            var html = await (await web.GetAsync($"/yanyazar/proje{page}")).Content.ReadAsStringAsync();
            Assert.DoesNotContain("<b>Ali", html);
            Assert.Contains("class=\"co-authors\"", html);
            Assert.Matches(@"yanyazar .{0,40}Claude Opus", WebUtility.HtmlDecode(Plain(html)));
        }

        var list = await (await web.GetAsync("/yanyazar/proje")).Content.ReadAsStringAsync();
        Assert.Single(Regex.Matches(list, "class=\"co-authors\"")); // Only a real trailer counts, as for git.

        var stats = WebUtility.HtmlDecode(Plain(await (await web.GetAsync("/yanyazar/proje/stats")).Content.ReadAsStringAsync()));
        Assert.Matches(@"Claude Opus .{0,20}1 kez yan yazar", stats);
        Assert.Contains("2 commit", stats);
    }

    [Fact]
    public async Task Squash_keeps_everybody_who_worked_on_it()
    {
        var user = await app.AddUserAsync("yantek");
        var repo = await app.AddRepoAsync(user, "proje");
        using var git = new GitClient(app.BaseAddress, "yantek", app.TokenOf("yantek"));
        var work = await git.CloneAsync("yantek", "proje");
        await git.CommitAsync(work, "a.txt", "1\n", $"ilk\n\nCo-authored-by: Eski <eski@example.com>");
        await git.DoAsync(work, "push", "-q", "origin", "main");
        await git.DoAsync(work, "switch", "-q", "-c", "yeni");
        await git.CommitAsync(work, "a.txt", "2\n", $"iki\n\nCo-authored-by: {Robot}");
        await git.DoAsync(work, "-c", "user.name=Başka Biri", "-c", "user.email=baska@example.com", "commit", "-q", "--allow-empty", "-m", "üç");
        await git.CommitAsync(work, "a.txt", "3\n", $"dört\n\nCo-authored-by: Claude <NOREPLY@robot.example>\nCo-authored-by: Ben <yantek@example.com>");
        await git.DoAsync(work, "push", "-q", "origin", "yeni");
        using var web = await WebClient.LoggedInAsync(app, "yantek");
        var tip = (await git.RunAsync(work, "rev-parse", "HEAD")).Output.Trim();
        Assert.Equal(HttpStatusCode.Redirect, (await web.PostAsync(
            "/yantek/proje/pulls/new?branch=yeni&into=main", "", ("title", "Hepsi"), ("description", "Açıklama.\n\nReviewed-by: Veli <veli@example.com>\nCo-authored-by: Claude <noreply@robot.example>"))).StatusCode);

        Assert.Equal(HttpStatusCode.Redirect, (await web.PostAsync("/yantek/proje/pulls/1", "Merge", ("head", tip), ("way", "squash"))).StatusCode);

        var trailers = await app.Services.GetRequiredService<GitRunner>().RunAsync(
            ["--git-dir", app.PathOf(repo), "log", "-1", "--format=%an%n%(trailers:only)", "main"]);
        var lines = trailers.Output.Trim().Split('\n');

        // The description names nobody, and does not keep out whom a commit names.
        Assert.Equal("yantek", lines[0]);
        Assert.Equal(["Co-authored-by: Başka Biri <baska@example.com>", "Co-authored-by: Claude Opus <noreply@robot.example>"], lines[1..].Order(StringComparer.Ordinal));
    }
}
