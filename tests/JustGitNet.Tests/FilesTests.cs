using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using JustGitNet.Git;
using JustGitNet.Pages;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

/// <summary>A repository with ordinary files, a file with a history, and names that try to be something else.</summary>
public sealed class FilesApp : AppFixture
{
    private GitClient _git = null!;

    public string RepoPath { get; private set; } = null!;

    public string Work { get; private set; } = null!;

    public WebClient Browser { get; private set; } = null!;

    public static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0xFF, 0xFE];

    /// <summary>Names that git, an address or a page could take for something else.</summary>
    public static readonly string[] OddNames =
    [
        "--name-only", "-r", "*", "?", ":(top)x", ":!x", "50% #?&+;=.txt", "%2F", "%2e%2e", "a b", " boşluk ", "Çığ ş.txt", "\"tırnak\"",
        "<script>alert(1)</script>.txt", "sat\nir", "tab\tli", "HEAD", "main", "files", "...", "~", "😀.md", "con", "@{-1}",
    ];

    public Task<string> GitAsync(params string[] args) => _git.DoAsync(Work, args);

    public Task<string> IdAsync(string subject, string branch = "main") => GitAsync("log", "--format=%H", $"--grep=^{subject}$", branch);

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        var repo = await AddRepoAsync(await AddUserAsync("ali"), "proje");
        RepoPath = PathOf(repo);
        Browser = await WebClient.LoggedInAsync(this, "ali");
        _git = new GitClient(BaseAddress, "ali", TokenOf("ali"));
        Work = await _git.CloneAsync("ali", "proje");
        await GitAsync("config", "core.autocrlf", "false");

        await SaveAsync("bir", ("kod.txt", "a\nb\nc\n"), ("README.md", """
            # Proje <script>alert(1)</script>

            [kılavuz](docs/kılavuz.md#kurulum) [kök](/src/) [dışarı](../../../logout) [kötü](javascript:alert(1)) [site](https://example.com/)

            ![logo](docs/logo.png) ![uzak](https://example.com/a.png) ![kod](kod.txt)
            """), ("docs/kılavuz.md", "## Kurulum\n\n[geri](../README.md) [yan](./diğer.md) ![logo](logo.png)\n"));
        await SaveAsync("iki", ("kod.txt", "a\nB\nc\n"), ("src/Uygulama/Program.cs", "class P;\r\n"), ("src/az.txt", "z"));
        await GitAsync("rm", "--quiet", "kod.txt");
        await SaveAsync("silindi");
        await SaveAsync("üç", ("kod.txt", "a\nB\nc\nd\n"));
        await GitAsync("switch", "--quiet", "-c", "iş/1");
        await SaveAsync("dört", ("kod.txt", "a\nB\nc\nd\ne\n"), ("yalniz-iste.txt", "x\n"));
        await GitAsync("switch", "--quiet", "main");
        await SaveAsync("biçimler", ("bos.txt", ""), ("crlf.txt", "bir\r\n\r\niki"), ("html.html", "<script>alert(1)</script>\n"));
        await File.WriteAllBytesAsync(Path.Combine(Work, "docs", "logo.png"), Png);
        await File.WriteAllBytesAsync(Path.Combine(Work, "utf16.txt"), [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("şu\r\nbu\r\n")]);
        await File.WriteAllBytesAsync(Path.Combine(Work, "utf8bom.txt"), [.. Encoding.UTF8.GetPreamble(), .. "şu\n"u8]);
        await File.WriteAllTextAsync(Path.Combine(Work, "uzun.txt"), string.Concat(Enumerable.Range(1, 6000).Select(i => $"satır {i}\n")));
        await File.WriteAllTextAsync(Path.Combine(Work, "dev.txt"), new string('x', 3 * 1024 * 1024));
        await SaveAsync("diğerleri");
        await GitAsync("push", "--quiet", "origin", "main", "iş/1");

        // Not every system could check these out, so they are written into the history directly.
        static string Quote(string name) =>
            "\"" + string.Concat(Encoding.UTF8.GetBytes(name).Select(b => $"\\{Convert.ToString(b, 8).PadLeft(3, '0')}")) + "\"";
        var stream = "blob\nmark :1\ndata 6\ntuhaf\n" + "blob\nmark :2\ndata 7\nkod.txt\n"
            + "commit refs/heads/tuhaf\ncommitter Yazar <y@example.com> 1700000000 +0300\ndata 5\ntuhaf\n"
            + string.Concat(OddNames.Select(name => $"M 100644 :1 {Quote(name)}\nM 100644 :1 {Quote("klasör/" + name + "/" + name)}\n"))
            + "M 120000 :2 bag\nM 160000 0123456789012345678901234567890123456789 modul\n\n"
            + "commit refs/heads/kalabalik\ncommitter Yazar <y@example.com> 1700000000 +0300\ndata 9\nkalabalik\n"
            + string.Concat(Enumerable.Range(1, 1100).Select(i => $"M 100644 :1 d{i:0000}\n")) + "M 100644 :1 zz/x\n\n"
            + string.Concat(Enumerable.Range(1, 25).Select(i =>
                $"commit refs/heads/cok\ncommitter Yazar <y@example.com> {1700000000 + i} +0300\ndata {6 + i.ToString().Length}\ndurak {i}\nM 100644 inline çok.txt\ndata {i * 2}\n{string.Concat(Enumerable.Repeat("x\n", i))}\n"));
        Assert.Equal(0, (await _git.RunWithInputAsync(RepoPath, stream, "-c", "core.protectNTFS=false", "fast-import", "--quiet")).ExitCode);
    }

    private async Task SaveAsync(string message, params (string File, string Content)[] files)
    {
        foreach (var (file, content) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Work, file))!);
            await File.WriteAllTextAsync(Path.Combine(Work, file), content);
        }

        await GitAsync("add", "--all");
        await GitAsync("commit", "--quiet", "-m", message);
    }

    public override async Task DisposeAsync()
    {
        Browser.Dispose();
        _git.Dispose();
        await base.DisposeAsync();
    }
}

public partial class FilesTests(FilesApp app) : IClassFixture<FilesApp>
{
    private GitReader Reader => app.Services.GetRequiredService<GitReader>();

    private FileReader Files => app.Services.GetRequiredService<FileReader>();

    private async Task<string> TipAsync(string branch = "main") => (await Reader.ListBranchesAsync(app.RepoPath)).Single(b => b.Name == branch).Tip;

    private async Task<FileContent> ReadAsync(string path) =>
        await Files.ReadAsync(app.RepoPath, (await Files.FindAsync(app.RepoPath, await TipAsync(), path))!);

    private static string Address(string path, string page = "files", string query = "branch=main") =>
        $"/ali/proje/{page}/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}?{query}";

    // ---- Reading ----

    [Theory]
    [InlineData("main", "")]
    [InlineData("main", "docs")]
    [InlineData("tuhaf", "")]
    [InlineData("tuhaf", "klasör/a b")]
    public async Task A_folder_has_what_git_lists(string branch, string path)
    {
        var folder = await Files.FindAsync(app.RepoPath, await TipAsync(branch), path);
        var content = await Files.ListAsync(app.RepoPath, folder!);

        var real = (await app.Services.GetRequiredService<GitRunner>().RunAsync(["--git-dir", app.RepoPath, "ls-tree", "-z", "-l", $"{branch}:{path}"]))
            .Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split([' ', '\t'], 5, StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(real.Select(f => (f[2], f[3] == "-" ? 0 : long.Parse(f[3]))).Order(), content.Items.Select(e => (e.Id, e.Size)).Order());
        Assert.All(content.Items, entry => Assert.Equal(path.Length == 0 ? entry.Name : $"{path}/{entry.Name}", entry.Path));
        Assert.False(content.IsCut);
        var kinds = content.Items.Select(e => e.Kind == EntryKind.Folder).ToList();
        Assert.Equal(kinds.OrderDescending(), kinds);
    }

    [Fact]
    public async Task Every_name_leads_to_its_own_file()
    {
        var tip = await TipAsync("tuhaf");
        foreach (var name in FilesApp.OddNames.SelectMany(name => new[] { name, $"klasör/{name}/{name}" }))
        {
            var entry = await Files.FindAsync(app.RepoPath, tip, name);
            Assert.True(entry is { Kind: EntryKind.File } && entry.Path == name, name);
            Assert.Equal(["tuhaf"], (await Files.ReadAsync(app.RepoPath, entry)).Lines);
        }

        Assert.Equal(EntryKind.Link, (await Files.FindAsync(app.RepoPath, tip, "bag"))!.Kind);
        Assert.Equal(EntryKind.Module, (await Files.FindAsync(app.RepoPath, tip, "modul"))!.Kind);
    }

    [Theory]
    [InlineData("yok")]
    [InlineData("*")]
    [InlineData("k*")]
    [InlineData(":(glob)**")]
    [InlineData(":/kod.txt")]
    [InlineData("--name-only")]
    [InlineData("..")]
    [InlineData("docs/../kod.txt")]
    [InlineData("./kod.txt")]
    [InlineData("docs//logo.png")]
    [InlineData("/kod.txt")]
    [InlineData("kod.txt/")]
    [InlineData("kod.txt/x")]
    [InlineData("KOD.TXT")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("//sunucu/pay")]
    public async Task Nothing_else_is_found(string path) => Assert.Null(await Files.FindAsync(app.RepoPath, await TipAsync(), path));

    [Fact]
    public async Task Text_is_read_as_people_wrote_it()
    {
        static void Equal(string[] lines, FileContent content)
        {
            Assert.Equal(lines, content.Lines);
            Assert.False(content.IsBinary || content.IsCut);
        }

        Equal(["bir", "", "iki"], await ReadAsync("crlf.txt"));
        Equal(["şu", "bu"], await ReadAsync("utf16.txt"));
        Equal(["şu"], await ReadAsync("utf8bom.txt"));
        Equal([], await ReadAsync("bos.txt"));
        Assert.True((await ReadAsync("docs/logo.png")).IsBinary);
    }

    [Fact]
    public async Task Large_things_are_cut()
    {
        var lines = await ReadAsync("uzun.txt");
        Assert.Equal((FileReader.MaxLines, true, "satır 5000"), (lines.Lines.Count, lines.IsCut, lines.Lines[^1]));
        var wide = await ReadAsync("dev.txt");
        Assert.True(wide.IsCut);
        Assert.InRange(Assert.Single(wide.Lines).Length, FileReader.MaxLength, FileReader.MaxLength + 100_000);

        var folder = await Files.ListAsync(app.RepoPath, (await Files.FindAsync(app.RepoPath, await TipAsync("kalabalik"), ""))!);
        Assert.Equal((FileReader.MaxEntries, true, "zz"), (folder.Items.Count, folder.IsCut, folder.Items[0].Name));
    }

    // ---- The line of a file ----

    [Theory]
    [InlineData("main", "kod.txt", "üç iki bir")]
    [InlineData("iş/1", "kod.txt", "dört üç iki bir")]
    [InlineData("tuhaf", "*", "tuhaf")]
    [InlineData("main", "yok", "")]
    public async Task Stations_are_the_commits_that_changed_the_file(string branch, string path, string subjects)
    {
        var stations = await Reader.ListChangesAsync(app.RepoPath, await TipAsync(branch), path, 10);
        Assert.Equal(subjects, string.Join(' ', stations.Select(s => s.Subject)));
    }

    [Fact]
    public async Task A_conflict_solved_in_a_merge_is_a_station_too()
    {
        using var git = new GitClient(app.BaseAddress, "ali", "unused");
        var work = git.NewFolder();
        await git.DoAsync(work, "init", "--quiet");
        await git.CommitAsync(work, "a.txt", "1\n", "ilk");
        await git.DoAsync(work, "switch", "--quiet", "-c", "yan");
        await git.CommitAsync(work, "a.txt", "yan\n", "yan");
        await git.DoAsync(work, "switch", "--quiet", "main");
        await git.CommitAsync(work, "a.txt", "ana\n", "ana");
        await git.RunAsync(work, "merge", "yan");
        await git.CommitAsync(work, "a.txt", "ikisi\n", "birleşme");

        var path = Path.Combine(work, ".git");
        var tip = await git.DoAsync(work, "rev-parse", "HEAD");
        var stations = await Reader.ListChangesAsync(path, tip, "a.txt", 10);
        Assert.Equal(["birleşme", "ilk"], [stations[0].Subject, stations[^1].Subject]);
        Assert.Equal(4, stations.Count);
        Assert.Equal([tip], await Reader.FindOriginsAsync(path, tip, "a.txt", 1));
    }

    [Theory]
    [InlineData("main", "kod.txt")]
    [InlineData("iş/1", "kod.txt")]
    [InlineData("cok", "çok.txt")]
    [InlineData("main", "crlf.txt")]
    [InlineData("tuhaf", "--name-only")]
    [InlineData("tuhaf", "sat\nir")]
    public async Task Lines_come_from_where_git_blame_says(string branch, string path)
    {
        var tip = await TipAsync(branch);
        var count = (await Files.ReadAsync(app.RepoPath, (await Files.FindAsync(app.RepoPath, tip, path))!)).Lines.Count;
        var real = await app.Services.GetRequiredService<GitRunner>().RunAsync(["--git-dir", app.RepoPath, "blame", "-s", "-l", "--root", tip, "--", path]);
        var ids = real.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line[..40]);
        Assert.Equal(ids, await Reader.FindOriginsAsync(app.RepoPath, tip, path, count));
        Assert.Equal(ids.Take(1), await Reader.FindOriginsAsync(app.RepoPath, tip, path, 1));
    }

    [Fact]
    public async Task Riding_to_a_station_shows_the_file_of_that_day()
    {
        var now = await app.Browser.GetTextAsync(Address("kod.txt"));
        var (one, two, three) = (await app.IdAsync("bir"), await app.IdAsync("iki"), await app.IdAsync("üç"));
        Assert.Equal([one, two, three], StationsOf(now).Select(s => s.Id));
        Assert.Equal(three, StationsOf(now).Single(s => s.IsCurrent).Id);
        Assert.Equal(["a", "B", "c", "d"], LinesOf(now));
        Assert.DoesNotContain("Geçmişe bakıyorsunuz", now);
        Assert.DoesNotContain(" new\"", now); // Nobody has gone anywhere yet.

        var then = await app.Browser.GetTextAsync(Address("kod.txt", query: $"branch=main&commit={two}"));
        Assert.Equal([one, two, three], StationsOf(then).Select(s => s.Id)); // The line stays the same, only the train moves.
        Assert.Equal(two, StationsOf(then).Single(s => s.IsCurrent).Id);
        Assert.Equal(["a", "B", "c"], LinesOf(then));
        Assert.Contains("Geçmişe bakıyorsunuz", then);
        Assert.Contains("3 satırdan 1 tanesi bu durakta bindi", then);
        Assert.Matches("<tr id=\"L2\" class=\"s1 lane-1 new\">", then);
        Assert.Matches("<tr id=\"L1\" class=\"s2 lane-2\">", then);

        var first = await app.Browser.GetTextAsync(Address("kod.txt", query: $"branch=main&commit={one}"));
        Assert.Contains("Bütün satırlar bu durakta bindi", first);
        Assert.DoesNotContain(" new\"", first);
    }

    [Fact]
    public async Task Between_two_stations_the_train_waits_at_the_earlier_one()
    {
        // "silindi" is between them; there the file does not exist. "biçimler" comes after the last one.
        var later = await app.Browser.GetTextAsync(Address("kod.txt", query: $"branch=main&commit={await app.IdAsync("biçimler")}"));
        Assert.Equal(await app.IdAsync("üç"), StationsOf(later).Single(s => s.IsCurrent).Id);

        var gone = await app.Browser.GetAsync(Address("kod.txt", query: $"branch=main&commit={await app.IdAsync("silindi")}"));
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Contains("Burada yok", await WebClient.TextAsync(gone));

        // A commit alone has the line that ends there.
        var alone = await app.Browser.GetTextAsync(Address("kod.txt", query: $"commit={await app.IdAsync("iki")}"));
        Assert.Equal([await app.IdAsync("bir"), await app.IdAsync("iki")], StationsOf(alone).Select(s => s.Id));
    }

    [Fact]
    public async Task A_long_line_goes_on_before_the_oldest_station_shown()
    {
        var html = await app.Browser.GetTextAsync(Address("çok.txt", query: "branch=cok"));
        var stations = StationsOf(html);
        Assert.Equal(FileLine.MaxStations, stations.Count);
        Assert.Matches("<tr id=\"L25\" class=\"s0 lane-0\">", html);
        Assert.Matches("<tr id=\"L5\" class=\"older\">", html);

        var more = MorePattern().Match(html).Groups[1].Value;
        var older = StationsOf(await app.Browser.GetTextAsync(more));
        Assert.Equal((6, stations[0].Id), (older.Count, older[^1].Id));
        Assert.True(older[^1].IsCurrent);
    }

    private static List<(string Id, bool IsCurrent)> StationsOf(string html) =>
        StationPattern().Matches(html).Select(m => (m.Groups[1].Value, m.Value.Contains("aria-current"))).ToList();

    private static List<string> LinesOf(string html) => LinePattern().Matches(html).Select(m => m.Groups[1].Value).ToList();

    // ---- Pages ----

    [Fact]
    public async Task The_first_page_has_the_files_and_the_readme()
    {
        var html = await app.Browser.GetTextAsync("/ali/proje/files");
        Assert.Contains(Address("docs"), html);
        Assert.Contains(Address("kod.txt"), html);
        Assert.Contains("<div class=\"markdown\"><h2 id=\"proje-alert1\">Proje alert(1)</h2>", html);
        Assert.Contains($"href=\"{Address("docs/kılavuz.md")}#kurulum\"", html);
        Assert.Contains($"href=\"{Address("src")}\">kök", html);
        Assert.Contains($"<img src=\"{Address("docs/logo.png", "raw")}\" alt=\"logo\"", html);
        Assert.Contains("href=\"https://example.com/a.png\">uzak", html);
        Assert.Contains($"href=\"{Address("kod.txt")}\">kod</a>", html); // Not a picture.
        Assert.DoesNotContain("javascript:", html);
        Assert.DoesNotContain("logout\">dışarı", html);
        Assert.DoesNotContain("<img src=\"http", html);
    }

    [Fact]
    public async Task A_markdown_file_has_its_source_too()
    {
        var html = await app.Browser.GetTextAsync(Address("docs/kılavuz.md"));
        Assert.Contains("<h3 id=\"kurulum\">Kurulum</h3>", html);
        Assert.Contains(Address("docs/diğer.md"), html);
        Assert.Contains($"<img src=\"{Address("docs/logo.png", "raw")}\"", html);
        Assert.Contains($"{Address("docs/kılavuz.md")}&source=true", html);

        var source = await app.Browser.GetTextAsync(Address("docs/kılavuz.md") + "&source=true");
        Assert.Equal("<span class=\"hl-k\">## Kurulum</span>", LinesOf(source)[0]);
        Assert.DoesNotContain("class=\"markdown\"", source);
    }

    [Fact]
    public async Task Code_is_shown_as_text()
    {
        var response = await app.Browser.GetAsync(Address("html.html"));
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", ColourPattern().Replace(await response.Content.ReadAsStringAsync(), "$1"));
        Assert.Contains("Metin dosyası değil", await app.Browser.GetTextAsync(Address("docs/logo.png")));
        Assert.Contains("Dosya boş", await app.Browser.GetTextAsync(Address("bos.txt")));
        Assert.Contains("yalnızca başı gösteriliyor", await app.Browser.GetTextAsync(Address("uzun.txt")));
        Assert.Contains("sembolik bağ", await app.Browser.GetTextAsync(Address("bag", query: "branch=tuhaf")));
        Assert.Contains("alt modül", await app.Browser.GetTextAsync(Address("modul", query: "branch=tuhaf")));
        Assert.Contains("yalnızca ilk 1000 öğe", await app.Browser.GetTextAsync(Address("", query: "branch=kalabalik")));
    }

    [Theory]
    [InlineData("/ali/proje/files")]
    [InlineData("/ali/proje/files?branch=tuhaf")]
    [InlineData("/ali/proje/files/kod.txt?branch=i%C5%9F%2F1")]
    public async Task Every_link_leads_somewhere(string start)
    {
        // Follows every link about files, as a visitor could, from the addresses exactly as they are on the pages.
        var seen = new HashSet<string> { start };
        for (var next = seen.ToList(); next.Count > 0 && seen.Count < 120;)
        {
            var found = new System.Collections.Concurrent.ConcurrentBag<string>();
            await Parallel.ForEachAsync(next, new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (address, _) =>
            {
                var response = await app.Browser.GetAsync(address);

                // What a README names need not be there, or not yet.
                var isFromReadme = address.Contains("/files/docs/di%C4%9Fer.md") || address.Contains("/raw/docs/logo.png") || address.Contains("/files/src?");
                Assert.True(response.StatusCode == HttpStatusCode.OK || isFromReadme, $"{response.StatusCode} {address}");
                if (response.Content.Headers.ContentType?.MediaType == "text/html")
                {
                    foreach (Match link in LinkPattern().Matches(await response.Content.ReadAsStringAsync()))
                    {
                        found.Add(WebUtility.HtmlDecode(link.Groups[1].Value).Split('#')[0]);
                    }
                }
            });
            next = found.Where(target => target.StartsWith("/ali/proje/files") || target.StartsWith("/ali/proje/raw")).Where(seen.Add).ToList();
        }

        Assert.True(seen.Count > 10, $"{seen.Count}");
    }

    [Fact]
    public async Task Code_is_shown_in_its_language()
    {
        var html = await app.Browser.GetAsync(Address("src/Uygulama/Program.cs"));
        var page = await html.Content.ReadAsStringAsync();
        Assert.Contains("C# · 1 satır", WebUtility.HtmlDecode(page));
        Assert.Contains("<td><span class=\"hl-k\">class</span> <span class=\"hl-t\">P</span>;</td>", page);

        // Its tags are text, coloured or not.
        page = await (await app.Browser.GetAsync(Address("html.html"))).Content.ReadAsStringAsync();
        Assert.Contains("HTML · 1 satır", page);
        Assert.Contains("&lt;<span class=\"hl-t\">script</span>&gt;", page);
        Assert.DoesNotContain("<script>alert", page);

        Assert.DoesNotContain("hl-", await (await app.Browser.GetAsync(Address("kod.txt"))).Content.ReadAsStringAsync());
        Assert.Contains("Markdown · ", await app.Browser.GetTextAsync(Address("README.md")));
    }

    [Fact]
    public async Task Another_branch_has_its_own_files()
    {
        Assert.Contains("yalniz-iste.txt", await app.Browser.GetTextAsync("/ali/proje/files?branch=i%C5%9F%2F1"));
        Assert.DoesNotContain("yalniz-iste.txt", await app.Browser.GetTextAsync("/ali/proje/files"));

        // Choosing a branch on a file's page may lead to nothing. The way back stays open.
        var missing = await app.Browser.GetAsync(Address("yalniz-iste.txt"));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var html = await WebClient.TextAsync(missing);
        Assert.Contains("main branch'inde yok", html);
        Assert.Contains("<select id=\"branch\"", html);

        Assert.Contains("/ali/proje/files?branch=i%C5%9F%2F1", await app.Browser.GetTextAsync("/ali/proje?branch=i%C5%9F%2F1"));
    }

    [Fact]
    public async Task A_commit_leads_to_the_files_it_had()
    {
        var id = await app.IdAsync("bir");
        Assert.Contains($"/ali/proje/files?commit={id}", await app.Browser.GetTextAsync($"/ali/proje/commit/{id}"));
        var html = await app.Browser.GetTextAsync($"/ali/proje/files?commit={id}");
        Assert.Contains(Address("kod.txt", query: $"commit={id}"), html);
        Assert.DoesNotContain("bos.txt", html);
    }

    [Theory]
    [InlineData("?branch=yok")]
    [InlineData("?branch=--all")]
    [InlineData("?commit=main")]
    [InlineData("?commit=--all")]
    [InlineData("?commit=0123456789012345678901234567890123456789")]
    [InlineData("?branch=yok&commit={id}")]
    [InlineData("/yok")]
    [InlineData("/%2e%2e/%2e%2e")]
    [InlineData("/docs//logo.png")]
    [InlineData("/a%00b")]
    public async Task What_does_not_exist_is_not_found(string address)
    {
        address = address.Replace("{id}", await app.IdAsync("bir"));
        foreach (var page in new[] { "files", "raw" })
        {
            var status = (await app.Browser.GetAsync($"/ali/proje/{page}{address}")).StatusCode;
            Assert.True(status is HttpStatusCode.NotFound or HttpStatusCode.BadRequest, $"{page} {status}");
        }
    }

    // ---- Downloads ----

    [Theory]
    [InlineData("docs/logo.png", "image/png")]
    [InlineData("html.html", "application/octet-stream")]
    [InlineData("crlf.txt", "application/octet-stream")]
    [InlineData("bos.txt", "application/octet-stream")]
    [InlineData("dev.txt", "application/octet-stream")]
    public async Task A_download_is_the_file_and_never_a_page(string path, string type)
    {
        var response = await app.Browser.GetAsync(Address(path, "raw"));
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(app.Work, path)), await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(type, response.Content.Headers.ContentType!.ToString());
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal(Path.GetFileName(path), response.Content.Headers.ContentDisposition.FileNameStar);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.EndsWith("sandbox", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
    }

    [Theory]
    [InlineData("docs", "main")]
    [InlineData("", "main")]
    [InlineData("bag", "tuhaf")]
    [InlineData("modul", "tuhaf")]
    public async Task Only_files_can_be_downloaded(string path, string branch) =>
        Assert.Equal(HttpStatusCode.NotFound, (await app.Browser.GetAsync(Address(path, "raw", $"branch={branch}"))).StatusCode);

    [Fact]
    public async Task Nothing_may_be_kept_for_others()
    {
        // Proxies such as Cloudflare keep addresses that end like a picture, whoever asked for them.
        using var visitor = new WebClient(app.BaseAddress);
        foreach (var browser in new[] { app.Browser, visitor })
        {
            foreach (var address in new[] { Address("docs/logo.png"), Address("docs/logo.png", "raw"), Address("docs/yok.png", "raw"), Address("docs/yok.css") })
            {
                var response = await browser.GetAsync(address);
                var cache = response.Headers.CacheControl;
                Assert.True(cache is { Private: true } or { NoStore: true }, $"{response.StatusCode} {address}: {cache}");
                Assert.Equal(browser == visitor, response.StatusCode == HttpStatusCode.Redirect);
            }
        }
    }

    [Fact]
    public async Task Strangers_cannot_tell_that_it_exists()
    {
        await app.AddUserAsync("yabanci");
        using var browser = await WebClient.LoggedInAsync(app, "yabanci");
        foreach (var address in new[] { "/ali/proje/files", Address("kod.txt"), Address("kod.txt", "raw"), Address("yok") })
        {
            var response = await browser.GetAsync(address);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.DoesNotContain("Burada yok", await WebClient.TextAsync(response));
        }
    }

    [Theory]
    [InlineData(0, "0 bayt")]
    [InlineData(1023, "1023 bayt")]
    [InlineData(1536, "1,5 KB")]
    [InlineData(5 * 1024 * 1024, "5 MB")]
    [InlineData(3L * 1024 * 1024 * 1024, "3 GB")]
    public void Sizes_are_readable(long bytes, string text) => Assert.Equal(text, FileSize.Format(bytes));

    [GeneratedRegex("<a class=\"station [^>]*commit=([0-9a-f]{40})[^>]*>")]
    private static partial Regex StationPattern();

    [GeneratedRegex("<a class=\"more\" href=\"([^\"]*)\"")]
    private static partial Regex MorePattern();

    [GeneratedRegex("<td class=\"number\">.*?</td><td>(.*?)</td></tr>", RegexOptions.Singleline)]
    private static partial Regex LinePattern();

    [GeneratedRegex("<span class=\"hl-[a-z]\">([^<>]*)</span>")]
    private static partial Regex ColourPattern();

    [GeneratedRegex("(?:href|src)=\"([^\"]*)\"")]
    private static partial Regex LinkPattern();
}
