using System.Net;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;

namespace JustGitNet.Tests;

public sealed class SearchTests(AppFixture app) : IClassFixture<AppFixture>
{
    private async Task<(Repository Repo, GitClient Git, string Work)> PrepareAsync(string owner)
    {
        var user = await app.AddUserAsync(owner);
        var repo = await app.AddRepoAsync(user, "proje");
        var git = new GitClient(app.BaseAddress, owner, app.TokenOf(owner));
        return (repo, git, await git.CloneAsync(owner, "proje"));
    }

    private async Task<SearchResult> FindAsync(Repository repo, string query, params string[] branches)
    {
        var path = await app.WithServiceAsync((RepoService repos) => Task.FromResult(repos.PathOf(repo.Id)));
        var all = await app.WithServiceAsync((GitReader reader) => reader.ListBranchesAsync(path));
        var where = branches.Length == 0 ? all : [.. branches.Select(name => all.Single(b => b.Name == name))];
        return await app.WithServiceAsync((CodeSearch search) => search.FindAsync(path, CodeSearch.Clean(query)!, where));
    }

    private static async Task<string> HtmlAsync(WebClient browser, string path) => await (await browser.GetAsync(path)).Content.ReadAsStringAsync();

    private static string[] Show(SearchResult result) =>
        [.. result.Files.Select(f => $"{f.Path} [{string.Join(' ', f.Branches)}] {string.Join('|', f.Lines.Select(l => $"{l.Number}:{l.Text}"))}")];

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("a", null)]
    [InlineData(" ab ", "ab")]
    [InlineData("a\nb", "a b")]
    [InlineData("a\0b", "a b")]
    [InlineData("--all", "--all")]
    public void A_query_is_one_line_of_some_length(string? typed, string? query) => Assert.Equal(query, CodeSearch.Clean(typed));

    [Fact]
    public void A_query_has_a_greatest_length()
    {
        Assert.NotNull(CodeSearch.Clean(new string('a', CodeSearch.MaxQueryLength)));
        Assert.Null(CodeSearch.Clean(new string('a', CodeSearch.MaxQueryLength + 1)));
    }

    [Fact]
    public async Task Finds_a_text_as_it_is_typed_whatever_its_case()
    {
        var (repo, git, work) = await PrepareAsync("arayan");
        using var _ = git;
        await git.CommitAsync(work, "a.txt", "Dünya güzel\r\nbaşka\nDÜNYA İKİ\n[a-z].* \\E $x\n--all -e\n'tek' \"çift\"\n", "1");
        await git.DoAsync(work, "push", "-q", "origin", "main");

        Assert.Equal(["a.txt [main] 1:Dünya güzel|3:DÜNYA İKİ"], Show(await FindAsync(repo, "dÜnya", "main")));
        foreach (var (query, line) in new[] { ("[a-z].*", 4), ("\\E $X", 4), (".* \\", 4), ("--all", 5), ("-e", 5), ("'TEK' \"ÇİFT", 0), ("'tek' \"ÇIFT", 6), (":(glob)*", 0), ("güzel\nbaşka", 0) })
        {
            Assert.Equal(line == 0 ? [] : [line], (await FindAsync(repo, query, "main")).Files.SelectMany(f => f.Lines).Select(l => l.Number));
        }

        await app.AssertIntactAsync(repo);
        await TestFiles.AssertNoPreviewFoldersAsync();
    }

    [Fact]
    public async Task Tells_for_each_content_which_branches_have_it()
    {
        var (repo, git, work) = await PrepareAsync("dallar");
        using var _ = git;
        await git.CommitAsync(work, "ortak.txt", "aranan ortak\n", "1");
        await git.CommitAsync(work, "degisen.txt", "aranan ilk\n", "2");
        await git.CommitAsync(work, "silinen.txt", "aranan silinen\n", "3");
        await git.DoAsync(work, "switch", "-q", "-c", "bir");
        await git.CommitAsync(work, "degisen.txt", "aranan yeni\n", "4");
        Directory.CreateDirectory(Path.Combine(work, "klasör"));
        await git.CommitAsync(work, "klasör/yeni ş-dosya.txt", "aranan ek\n", "5");
        await git.DoAsync(work, "switch", "-q", "-c", "iki");
        await git.DoAsync(work, "rm", "-q", "silinen.txt");
        await git.CommitAsync(work, "kopya.txt", "aranan ek\n", "6");
        await git.DoAsync(work, "push", "-q", "origin", "main", "bir", "iki", "main:ayni");

        // Which of them changed last can depend on the clock, so the order of the others is not checked here.
        var found = await FindAsync(repo, "aranan");
        Assert.Equal(
            ["degisen.txt: ayni main -> aranan ilk", "degisen.txt: bir iki -> aranan yeni", "klasör/yeni ş-dosya.txt: bir iki -> aranan ek",
             "kopya.txt: iki -> aranan ek", "ortak.txt: ayni bir iki main -> aranan ortak", "silinen.txt: ayni bir main -> aranan silinen"],
            found.Files.Select(f => $"{f.Path}: {string.Join(' ', f.Branches.Order())} -> {f.Lines.Single().Text}").Order(StringComparer.Ordinal));
        Assert.All(found.Files.Where(f => f.Branches.Contains("main")), f => Assert.Equal("main", f.Branches[0]));
        Assert.False(found.IsCut || found.IsLate);

        Assert.Equal(["degisen.txt [iki] 1:aranan yeni"], Show(await FindAsync(repo, "aranan yeni", "iki")));
        Assert.Empty((await FindAsync(repo, "aranan yeni", "main")).Files);

        // Names too, and one that only another branch has.
        Assert.Equal(["klasör/yeni ş-dosya.txt"], (await FindAsync(repo, "YENI Ş")).Names.Select(n => n.Path));
        Assert.Equal([("kopya.txt", "iki")], (await FindAsync(repo, "kopya")).Names.Select(n => (n.Path, n.Branch)));
        Assert.Empty((await FindAsync(repo, "kopya", "main")).Names);
        await TestFiles.AssertNoPreviewFoldersAsync();
        Assert.Equal(["ortak.txt", "degisen.txt", "silinen.txt"], (await FindAsync(repo, ".txt", "main")).Names.Select(n => n.Path));
        await app.AssertIntactAsync(repo);
        await TestFiles.AssertNoPreviewFoldersAsync();
    }

    [Fact]
    public async Task Finds_commits_by_their_message_or_id()
    {
        var (repo, git, work) = await PrepareAsync("mesajci");
        using var _ = git;
        await git.CommitAsync(work, "a.txt", "1\n", "İlk sürüm\n\nHata #42 [x].* \\E düzeldi: GÜVENLİ <b>\nson satır");
        await git.CommitAsync(work, "a.txt", "2\n", "İkinci");
        await git.DoAsync(work, "switch", "-q", "-c", "yan");
        await git.CommitAsync(work, "a.txt", "3\n", "Yan işi #42");
        await git.CommitAsync(work, "a.txt", "4\n", "Geri alınan #42");
        var lost = (await git.DoAsync(work, "rev-parse", "HEAD")).Trim();
        await git.DoAsync(work, "push", "-q", "origin", "main", "yan");
        await git.DoAsync(work, "reset", "-q", "--hard", "HEAD~1");
        await git.DoAsync(work, "push", "-q", "--force", "origin", "yan");
        var side = (await git.DoAsync(work, "rev-parse", "HEAD")).Trim();
        var first = (await git.DoAsync(work, "rev-parse", "main~1")).Trim();

        async Task<string[]> Find(string query, params string[] branches)
        {
            var path = await app.WithServiceAsync((RepoService repos) => Task.FromResult(repos.PathOf(repo.Id)));
            var all = await app.WithServiceAsync((GitReader reader) => reader.ListBranchesAsync(path));
            var where = branches.Length == 0 ? all : [.. all.Where(b => branches.Contains(b.Name))];
            var found = await app.WithServiceAsync((CodeSearch search) => search.FindCommitsAsync(path, CodeSearch.Clean(query)!, where));
            Assert.False(found.IsCut || found.IsLate);
            return [.. found.Items.Select(c => $"{c.Info.Subject}|{c.Line}")];
        }

        const string line = "İlk sürüm|Hata #42 [x].* \\E düzeldi: GÜVENLİ <b>";
        Assert.Equal([line], await Find("#42", "main"));
        Assert.Equal(["Yan işi #42|", line], await Find("#42"));
        Assert.Equal([line], await Find("güvenlİ"));
        Assert.Equal([line], await Find("[X].* \\E d"));
        Assert.Equal(["İkinci|"], await Find("İKINCI"));
        Assert.Empty(await Find("..*"));
        Assert.Empty(await Find("--all"));

        // By id, but not one that was taken back, and only where it was looked for.
        Assert.Equal(["Yan işi #42|"], await Find(side[..8].ToUpperInvariant()));
        Assert.Equal(["Yan işi #42|"], await Find(side));
        Assert.Empty(await Find(side[..8], "main"));
        Assert.Empty(await Find(lost));
        Assert.Equal(["İlk sürüm|"], await Find(first[..7]));

        using var browser = await WebClient.LoggedInAsync(app, "mesajci");
        var html = await HtmlAsync(browser, "/mesajci/proje/search?q=%2342&branch=*");
        Assert.Contains($"href=\"/mesajci/proje/commit/{side}\">Yan işi <mark>#42</mark></a>", html);
        Assert.Contains("&lt;b&gt;", html);
        Assert.DoesNotContain(lost, html);
    }

    [Fact]
    public async Task Much_is_cut_and_says_so()
    {
        var (repo, git, work) = await PrepareAsync("cokbulan");
        using var _ = git;
        for (var i = 0; i < CodeSearch.MaxFiles + 5; i++)
        {
            await File.WriteAllTextAsync(Path.Combine(work, $"d{i:000}.txt"), $"sıradan {i}\n");
        }

        await File.WriteAllTextAsync(Path.Combine(work, "uzun.js"), new string('x', 3000) + "BURADA" + new string('y', 3000) + "\n");
        await File.WriteAllBytesAsync(Path.Combine(work, "ikili.bin"), [.. "ikilide BURADA"u8, 0, 1, 2]);
        await git.DoAsync(work, "add", ".");
        await git.CommitAsync(work, "satirlar.txt", string.Concat(Enumerable.Range(1, 30).Select(i => $"tekrar {i}\n")), "çok");
        await git.DoAsync(work, "push", "-q", "origin", "main");

        var many = await FindAsync(repo, "sıradan");
        Assert.True(many.IsCut);
        Assert.Equal(CodeSearch.MaxFiles, many.Files.Count);

        var lines = await FindAsync(repo, "tekrar");
        Assert.True(Assert.Single(lines.Files).HasMore);
        Assert.Equal(CodeSearch.MaxLinesPerFile, lines.Files[0].Lines.Count);
        Assert.False(lines.IsCut);

        // Of a very long line the part with the match, and nothing of files that are no text.
        var text = Assert.Single((await FindAsync(repo, "burada")).Files).Lines.Single().Text;
        Assert.Contains("xBURADAy", text);
        Assert.StartsWith("…", text);
        Assert.EndsWith("…", text);
        Assert.InRange(text.Length, 100, CodeSearch.MaxLineLength + 2);

        var names = await FindAsync(repo, ".txt");
        Assert.Equal((CodeSearch.MaxNames, true), (names.Names.Count, names.IsCut));
    }

    [Fact]
    public async Task The_page_searches_one_branch_or_all()
    {
        var (_, git, work) = await PrepareAsync("sayfali");
        using var _ = git;
        await git.CommitAsync(work, "a.txt", "ilk satır\n<b>kalın</b> & Kalın\n", "1");
        await git.DoAsync(work, "switch", "-q", "-c", "özellik/yeni");
        await git.CommitAsync(work, "b c.txt", "  a\n      yalnız burada\n    burada da\n", "2");
        await git.DoAsync(work, "push", "-q", "origin", "main", "özellik/yeni");
        await app.AddUserAsync("yabanciarayan");

        using var browser = await WebClient.LoggedInAsync(app, "sayfali");
        var page = await HtmlAsync(browser, "/sayfali/proje/search?q=kal%C4%B1n");
        Assert.Contains("<td>&lt;b&gt;<mark>kalın</mark>&lt;/b&gt; &amp; <mark>Kalın</mark></td>", page);
        Assert.Contains("/sayfali/proje/files/a.txt?branch=main#L2\"", page);

        Assert.Contains("Bulunamadı", await browser.GetTextAsync("/sayfali/proje/search?q=burada"));
        var everywhere = await HtmlAsync(browser, "/sayfali/proje/search?q=burada&branch=*");
        Assert.Contains("/sayfali/proje/files/b%20c.txt?branch=%C3%B6zellik%2Fyeni#L2\"", everywhere);
        Assert.Contains("<td>  yalnız <mark>burada</mark></td>", everywhere);
        Assert.Contains("<td><mark>burada</mark> da</td>", everywhere);
        Assert.Contains("bütün branch'lerde", await browser.GetTextAsync("/sayfali/proje/search?q=ilk&branch=*"));

        Assert.Contains("arasında olmalı", await browser.GetTextAsync("/sayfali/proje/search?q=a"));
        Assert.DoesNotContain("<script>", await HtmlAsync(browser, "/sayfali/proje/search?q=%3Cscript%3E"));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/sayfali/proje/search?q=ilk&branch=yok")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/sayfali/proje/search?q=ilk&branch=--all")).StatusCode);
        Assert.Contains("name=\"q\"", await HtmlAsync(browser, "/sayfali/proje/files"));

        using var stranger = await WebClient.LoggedInAsync(app, "yabanciarayan");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync("/sayfali/proje/search?q=ilk&branch=*")).StatusCode);
    }

    [Fact]
    public async Task An_empty_repository_has_nothing_to_search()
    {
        await app.AddRepoAsync(await app.AddUserAsync("bosarayan"), "proje");
        using var browser = await WebClient.LoggedInAsync(app, "bosarayan");
        Assert.Contains("Henüz aranacak", await browser.GetTextAsync("/bosarayan/proje/search?q=ilk"));
        Assert.Contains("Henüz aranacak", await browser.GetTextAsync("/bosarayan/proje/search?q=ilk&branch=*"));
    }
}
