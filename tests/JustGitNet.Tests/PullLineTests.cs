using System.Net;
using System.Text.RegularExpressions;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Tests;

public sealed class PullLineTests(AppFixture app) : IClassFixture<AppFixture>
{
    private const string Before = "bir\niki\nüç\ndört\nbeş\naltı\nyedi\nsekiz\ndokuz\non\n";
    private const string After = "bir\niki\nüç\ndört\nBEŞ\naltı\nyedi\nsekiz\ndokuz\non\n";

    private sealed record Setup(User Owner, Repository Repo, GitClient Git, string Work, WebClient Web) : IDisposable
    {
        public string Page => $"/{Owner.Username}/proje/pulls/1";

        public void Dispose()
        {
            Git.Dispose();
            Web.Dispose();
        }
    }

    /// <summary>A pull request that changes the fifth line of sayilar.txt.</summary>
    private async Task<Setup> PrepareAsync(string owner)
    {
        var user = await app.AddUserAsync(owner);
        var repo = await app.AddRepoAsync(user, "proje");
        var git = new GitClient(app.BaseAddress, owner, app.TokenOf(owner));
        var work = await git.CloneAsync(owner, "proje");
        await git.CommitAsync(work, "sayilar.txt", Before, "ilk");
        await git.DoAsync(work, "push", "-q", "origin", "main");
        await git.DoAsync(work, "switch", "-q", "-c", "yeni");
        await PushAsync(git, work, After, "büyüt");
        var web = await WebClient.LoggedInAsync(app, owner);
        Assert.Equal(HttpStatusCode.Redirect, (await web.PostAsync($"/{owner}/proje/pulls/new?branch=yeni&into=main", "", ("title", "Büyük beş"))).StatusCode);
        return new Setup(user, repo, git, work, web);
    }

    private static async Task PushAsync(GitClient git, string work, string content, string message)
    {
        await git.CommitAsync(work, "sayilar.txt", content, message);
        await git.DoAsync(work, "push", "-q", "origin", "yeni");
    }

    private static async Task<(string, string)[]> FormAsync(Setup s, int line, string text, string side = "new", string file = "sayilar.txt") =>
    [
        ("path", file), ("side", side), ("line", $"{line}"), ("text", text),
        ("head", (await s.Git.RunAsync(s.Work, "rev-parse", "origin/yeni")).Output.Trim()), ("into", (await s.Git.RunAsync(s.Work, "rev-parse", "origin/main")).Output.Trim()),
    ];

    private static async Task<string> SayAsync(Setup s, int line, string text, string side = "new", WebClient? who = null)
    {
        var response = await (who ?? s.Web).PostAsync(s.Page, "SayOnLine", await FormAsync(s, line, text, side));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var id = Regex.Match(response.Headers.Location!.ToString(), @"/pulls/1#s(\d+)$").Groups[1].Value;
        Assert.NotEmpty(id);
        return id;
    }

    private Task<List<PullEvent>> ReadAsync(Setup s) => app.WithServiceAsync((AppDbContext db) =>
        db.PullEvents.AsNoTracking().Where(e => db.PullRequests.Any(p => p.Id == e.PullRequestId && p.RepositoryId == s.Repo.Id)).OrderBy(e => e.Id).ToListAsync());

    private static async Task<string> HtmlAsync(Setup s, string query = "", WebClient? who = null) =>
        await (await (who ?? s.Web).GetAsync(s.Page + query)).Content.ReadAsStringAsync();

    /// <summary>The row of the change below which a talk stands, as "old new sign text"; null if it stands below none.</summary>
    private static string? RowAbove(string html, string id)
    {
        var at = html.IndexOf($"id=\"s{id}\"", StringComparison.Ordinal);
        return at < 0 ? null : Plain(Regex.Matches(html[..at], "<tr(?! class=\"said\").*?</tr>", RegexOptions.Singleline)[^1].Value);
    }

    private static string Plain(string html) => Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " ")), @"\s+", " ").Trim();

    [Fact]
    public async Task Stand_below_their_line_and_in_the_talk()
    {
        using var s = await PrepareAsync("satir");
        var added = await SayAsync(s, 5, "Neden **büyük**? <script>alert(1)</script>");
        var removed = await SayAsync(s, 5, "Bu kalsın", "old");
        var context = await SayAsync(s, 7, "Buna da bakalım");

        var html = await HtmlAsync(s);
        Assert.Equal("5 + BEŞ", RowAbove(html, added));
        Assert.Equal("5 − beş", RowAbove(html, removed));
        Assert.Equal("7 7 yedi", RowAbove(html, context));
        Assert.Contains("<strong>büyük</strong>", html);
        Assert.DoesNotContain("<script>alert", html);
        var talk = Plain(html[html.IndexOf("class=\"talk\"", StringComparison.Ordinal)..html.IndexOf("</ol>", html.IndexOf("class=\"talk\"", StringComparison.Ordinal), StringComparison.Ordinal)]);
        Assert.Matches("sayilar.txt.{0,60}− beş \\+ BEŞ.{0,40}Neden büyük", talk);
        Assert.DoesNotContain("eski hâli için", talk);
        Assert.Contains("3 yorum", await s.Web.GetTextAsync($"/{s.Owner.Username}/proje/pulls"));
        Assert.Contains("3 satır konuşması açık", Plain(html));
    }

    [Fact]
    public async Task Follow_their_line_until_it_changes()
    {
        using var s = await PrepareAsync("satirkay");
        var id = await SayAsync(s, 5, "Neden büyük?");
        var other = await SayAsync(s, 7, "Yedi?");

        await PushAsync(s.Git, s.Work, "sıfır\n" + After, "araya gir");
        var html = await HtmlAsync(s);
        Assert.Equal("6 + BEŞ", RowAbove(html, id));
        Assert.Equal("7 8 yedi", RowAbove(html, other));

        await PushAsync(s.Git, s.Work, After.Replace("BEŞ", "Beş", StringComparison.Ordinal), "düzelt");
        html = await HtmlAsync(s);
        Assert.Null(RowAbove(html, id));
        Assert.Equal("7 7 yedi", RowAbove(html, other));
        Assert.Contains("eski hâli için", html);
        Assert.Contains("BEŞ", html); // What it was about can still be read.

        // It can be answered there too, and its answer leads back to where it stands.
        var response = await s.Web.PostAsync(s.Page, "Reply", ("id", id), ("text", "Düzelttim"));
        Assert.EndsWith($"/pulls/1#y{id}", response.Headers.Location!.ToString());
        Assert.Contains("Düzelttim", await HtmlAsync(s));
    }

    [Fact]
    public async Task Are_answered_and_marked_as_done()
    {
        using var s = await PrepareAsync("satiryanit");
        await app.GrantAsync(s.Repo, await app.AddUserAsync("satirokur"), AccessLevel.Read);
        await app.GrantAsync(s.Repo, await app.AddUserAsync("satirbakar"), AccessLevel.Read);
        await app.AddUserAsync("satiryabanci");
        using var reader = await WebClient.LoggedInAsync(app, "satirokur");
        using var other = await WebClient.LoggedInAsync(app, "satirbakar");
        using var stranger = await WebClient.LoggedInAsync(app, "satiryabanci");
        var id = await SayAsync(s, 5, "Neden büyük?", who: reader);

        Assert.EndsWith($"#s{id}", (await s.Web.PostAsync(s.Page, "Reply", ("id", id), ("text", "Göze çarpsın"), ("back", "line"))).Headers.Location!.ToString());
        Assert.Matches("Neden büyük\\?.*Göze çarpsın", Plain(await HtmlAsync(s)));
        var events = await ReadAsync(s);
        Assert.Equal(int.Parse(id), events[1].ReplyToId);

        // Who has begun it, and those who may manage the pull request.
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsync(s.Page, "Done", ("id", id), ("value", "true"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync(s.Page, "Done", ("id", id), ("value", "true"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await reader.PostAsync(s.Page, "Done", ("id", id), ("value", "true"))).StatusCode);
        var html = await HtmlAsync(s);
        Assert.Contains("satirokur çözüldü dedi", Plain(html));
        Assert.DoesNotContain("satır konuşması açık", html);
        Assert.Equal(HttpStatusCode.Redirect, (await s.Web.PostAsync(s.Page, "Done", ("id", id), ("value", "false"))).StatusCode);
        Assert.Contains("1 satır konuşması açık", Plain(await HtmlAsync(s)));

        // An answer cannot be answered itself, and a comment with answers stays.
        Assert.Equal(HttpStatusCode.NotFound, (await s.Web.PostAsync(s.Page, "Reply", ("id", $"{events[1].Id}"), ("text", "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Web.PostAsync(s.Page, "Done", ("id", $"{events[1].Id}"), ("value", "true"))).StatusCode);
        Assert.Contains("yanıt", await WebClient.TextAsync(await reader.PostAsync(s.Page, "DeleteComment", ("id", id))));
        Assert.Equal(HttpStatusCode.Redirect, (await s.Web.PostAsync(s.Page, "DeleteComment", ("id", $"{events[1].Id}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await reader.PostAsync(s.Page, "DeleteComment", ("id", id))).StatusCode);
        Assert.Empty(await ReadAsync(s));
    }

    [Fact]
    public async Task Go_with_the_repository()
    {
        using var s = await PrepareAsync("satirsil");
        var id = await SayAsync(s, 5, "Neden?");
        await s.Web.PostAsync(s.Page, "Reply", ("id", id), ("text", "Çünkü"));
        await s.Web.PostAsync(s.Page, "Done", ("id", id), ("value", "true"));
        Assert.Equal(2, (await ReadAsync(s)).Count);

        Assert.Equal(OpStatus.Ok, (await app.WithServiceAsync((RepoService r) => r.DeleteAsync(s.Owner, s.Repo.Id, "satirsil/proje"))).Status);

        Assert.Empty(await ReadAsync(s));
    }

    [Fact]
    public async Task Need_a_line_that_is_there_and_was_seen()
    {
        using var s = await PrepareAsync("satiryok");
        async Task<string> RefusedAsync(params (string, string)[] form)
        {
            var response = await s.Web.PostAsync(s.Page, "SayOnLine", form);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await WebClient.TextAsync(response);
        }

        Assert.Contains("Bu satır artık", await RefusedAsync(await FormAsync(s, 99, "yazdığım")));
        Assert.Contains("Bu satır artık", await RefusedAsync(await FormAsync(s, 5, "x", file: "yok.txt")));
        Assert.Contains("Bu satır artık", await RefusedAsync(await FormAsync(s, 5, "x", side: "başka")));
        Assert.Contains("boş olamaz", await RefusedAsync(await FormAsync(s, 5, "  ")));
        var tooLong = await RefusedAsync(await FormAsync(s, 5, new string('a', PullService.MaxTextLength + 1)));
        Assert.Contains("en fazla", tooLong);

        var form = await FormAsync(s, 5, "yazdığım");
        await PushAsync(s.Git, s.Work, "sıfır\n" + After, "araya gir");
        var late = await RefusedAsync(form);
        Assert.Contains("yeni commit geldi", late);
        Assert.Contains("yazdığım</textarea>", late); // What was typed is not lost.
        Assert.Empty(await ReadAsync(s));

        Assert.Equal(HttpStatusCode.Redirect, (await s.Web.PostAsync(s.Page, "Close")).StatusCode);
        Assert.Contains("artık açık değil", await RefusedAsync(await FormAsync(s, 6, "x")));
    }

    [Fact]
    public async Task Can_be_written_without_a_script_and_stay_when_it_is_merged()
    {
        using var s = await PrepareAsync("satirbetiksiz");
        var html = await HtmlAsync(s);
        var link = Regex.Match(WebUtility.HtmlDecode(html), "href=\"(\\?at=[^\"#]*)[^\"]*\"[^>]*>5</a></td><td class=\"sign\">\\+").Groups[1].Value;
        Assert.NotEmpty(link);
        var form = await HtmlAsync(s, link);
        Assert.Matches("BEŞ.*?</tr>\\s*<tr class=\"said\".*?<textarea[^>]*autofocus", WebUtility.HtmlDecode(Regex.Replace(form, @"[\r\n]", " ")));
        foreach (var strange in new[] { "?at=", "?at=9-n5", "?at=1-n999999999999", "?at=1-x5", "?at=-1-n5", "?at=<b>" })
        {
            Assert.DoesNotContain("autofocus", await HtmlAsync(s, strange));
        }

        var id = await SayAsync(s, 5, "Son söz");
        form = await HtmlAsync(s, link);
        var forms = Regex.Matches(form, "<form[^>]*method=\"post\".*?</form>", RegexOptions.Singleline);
        Assert.InRange(forms.Count, 8, 30);
        Assert.All(forms, one => Assert.Contains("__RequestVerificationToken", one.Value));
        var head = (await s.Git.RunAsync(s.Work, "rev-parse", "yeni")).Output.Trim();
        Assert.Equal(HttpStatusCode.Redirect, (await s.Web.PostAsync(s.Page, "Merge", ("head", head), ("way", "merge"))).StatusCode);
        html = await HtmlAsync(s);
        Assert.Equal("5 + BEŞ", RowAbove(html, id));
        Assert.DoesNotContain("?at=", html);
    }

    [Theory]
    [InlineData("a|b|c|d", "a|b|c|d", 3, 3)]
    [InlineData("a|b|c|d", "x|y|a|b|c|d", 3, 5)]
    [InlineData("a|b|c|d", "a|b|c2|d", 3, null)]
    [InlineData("{|}|x|{|}", "{|}|x|y|{|}", 5, 6)] // The same text twice: what stands before it decides.
    [InlineData("x|}", "y|}", 2, null)] // A bracket alone tells nothing.
    [InlineData("x|return sonuç;", "y|return sonuç;", 2, 2)]
    [InlineData("}|a|b", "x|}|y", 1, null)] // Nothing was before it, so a bracket elsewhere is another one.
    [InlineData("{|a", "{|b", 1, 1)]
    [InlineData("return sonuç;|b", "y|return sonuç;", 1, 2)]
    public void A_line_is_found_again_by_its_text(string before, string after, int line, int? expected)
    {
        static FileDiff File(string text) => new("a", null, FileChange.Modified, false, 0, 0,
            [new(DiffLineKind.Note, null, null, "@@"), .. text.Split('|').Select((t, i) => new DiffLine(DiffLineKind.Added, null, i + 1, t))], false);
        var quote = LineTalk.Quote(File(before), line);

        var found = LineTalk.FindAgain(File(after), new PullEvent { Path = "a", Line = line, Quote = quote });

        Assert.Equal(expected, found is { } at ? File(after).Lines[at].New : null);
    }
}
