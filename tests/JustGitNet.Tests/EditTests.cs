using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

public sealed class EditTests(AppFixture app) : IClassFixture<AppFixture>
{
    private sealed record Setup(string Name, Repository Repo, GitClient Git, string Work, WebClient Web) : IDisposable
    {
        public string Root => $"/{Name}/proje";

        public void Dispose()
        {
            Git.Dispose();
            Web.Dispose();
        }
    }

    private async Task<Setup> PrepareAsync(string name, params (string Path, byte[] Content)[] files)
    {
        var user = await app.AddUserAsync(name);
        var repo = await app.AddRepoAsync(user, "proje");
        var git = new GitClient(app.BaseAddress, name, app.TokenOf(name));
        var work = await git.CloneAsync(name, "proje");
        await git.DoAsync(work, "config", "core.autocrlf", "false");
        foreach (var (path, content) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(work, path))!);
            await File.WriteAllBytesAsync(Path.Combine(work, path), content);
        }

        await git.DoAsync(work, "add", "-A");
        await git.DoAsync(work, "commit", "-q", "-m", "ilk");
        await git.DoAsync(work, "push", "-q", "origin", "main");
        return new Setup(name, repo, git, work, await WebClient.LoggedInAsync(app, name));
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private async Task<byte[]> ReadAsync(Setup s, string file, string branch = "main")
    {
        using var process = app.Services.GetRequiredService<GitRunner>().Start(["--git-dir", app.PathOf(s.Repo), "cat-file", "blob", $"refs/heads/{branch}:{file}"]);
        using var content = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(content);
        await process.WaitForExitAsync();
        return content.ToArray();
    }

    /// <summary>What a browser would show in the field, and send back.</summary>
    private static async Task<(string Text, string Head)> OpenAsync(WebClient web, string address)
    {
        var html = await (await web.GetAsync(address)).Content.ReadAsStringAsync();
        var text = WebUtility.HtmlDecode(Regex.Match(html, "<textarea id=\"text\"[^>]*>(.*?)</textarea>", RegexOptions.Singleline).Groups[1].Value);
        Assert.StartsWith("\n", text);
        return (text[1..], Regex.Match(html, "name=\"head\" value=\"([0-9a-f]+)\"").Groups[1].Value);
    }

    private static Task<HttpResponseMessage> SaveAsync(Setup s, string file, string text, string head, string way = "push", string branch = "", string message = "", WebClient? web = null) =>
        (web ?? s.Web).PostAsync($"{s.Root}/edit/{file}?branch=main", "", ("text", text.Replace("\n", "\r\n")), ("head", head), ("way", way), ("newBranch", branch), ("message", message));

    [Fact]
    public async Task A_change_becomes_a_commit()
    {
        using var s = await PrepareAsync("duzyaz", ("a b/oku.md", Utf8("# Baslik\n\nmetin\n")));
        Assert.Contains("/duzyaz/proje/edit/a%20b/oku.md?branch=main", await s.Web.GetTextAsync($"{s.Root}/files/a%20b/oku.md"));
        var (text, head) = await OpenAsync(s.Web, $"{s.Root}/edit/a%20b/oku.md?branch=main");
        Assert.Equal("# Baslik\n\nmetin\n", text);
        Assert.Contains("Dosyada bir değişiklik yok", await ReadPageAsync(await SaveAsync(s, "a%20b/oku.md", text, head)));

        var saved = await SaveAsync(s, "a%20b/oku.md", text.Replace("Baslik", "Başlık"), head);
        Assert.Equal("/duzyaz/proje/files/a%20b/oku.md?branch=main", saved.Headers.Location!.ToString());
        Assert.Equal("# Başlık\n\nmetin\n", Encoding.UTF8.GetString(await ReadAsync(s, "a b/oku.md")));
        await s.Git.DoAsync(s.Work, "pull", "-q");
        Assert.Equal("duzyaz|Update a b/oku.md", await s.Git.DoAsync(s.Work, "log", "-1", "--format=%an|%s"));
        Assert.Contains("branch=main", (await SaveAsync(s, "a%20b/oku.md", "x\n", await s.Git.DoAsync(s.Work, "rev-parse", "HEAD"), message: "Kısalt\n\nÇünkü")).Headers.Location!.ToString());
        await s.Git.DoAsync(s.Work, "pull", "-q");
        Assert.Equal("Kısalt|Çünkü", await s.Git.DoAsync(s.Work, "log", "-1", "--format=%s|%b"));
        Assert.Equal(3, await app.WithServiceAsync((AppDbContext db) => db.Pushes.CountAsync(p => p.RepositoryId == s.Repo.Id)));
    }

    [Theory]
    [InlineData("crlf", "bir\r\niki\r\nuc", "bir\r\nIKI\r\nuc")]
    [InlineData("bom", "\uFEFFbir\niki\n", "\uFEFFbir\nIKI\n")]
    [InlineData("karisik", "bir\niki\r\nuc\r\n", "bir\nIKI\nuc\r\n")]
    [InlineData("garip", "bir\fx\u2028y\niki\n", "bir\fx\u2028y\nIKI\n")]
    [InlineData("bosluk", "\n\n iki \n\n", "\n\n IKI \n\n")]
    public async Task Everything_else_stays_as_it_was(string name, string before, string after)
    {
        using var s = await PrepareAsync("duz" + name, ("a.txt", Utf8(before)));
        var (text, head) = await OpenAsync(s.Web, $"{s.Root}/edit/a.txt?branch=main");
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(s, "a.txt", text.Replace("iki", "IKI"), head)).StatusCode);
        Assert.Equal(Utf8(after), await ReadAsync(s, "a.txt"));
    }

    [Fact]
    public async Task What_a_form_cannot_bring_back_is_not_offered()
    {
        using var s = await PrepareAsync("duzolmaz", ("latin.txt", [0x73, 0xFE, 0x0A]), ("cr.txt", Utf8("a\rb\n")), ("iki.bin", [1, 0, 2]), ("k/a.txt", Utf8("a\n")));
        foreach (var file in new[] { "latin.txt", "cr.txt", "iki.bin" })
        {
            Assert.Contains("Bu dosya burada düzenlenemez", await s.Web.GetTextAsync($"{s.Root}/edit/{file}"));
        }

        Assert.Equal(HttpStatusCode.NotFound, (await s.Web.GetAsync($"{s.Root}/edit/k")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Web.GetAsync($"{s.Root}/edit/yok.txt")).StatusCode);
    }

    [Fact]
    public async Task Others_may_have_changed_the_file_meanwhile()
    {
        using var s = await PrepareAsync("duzara", ("a.txt", Utf8("1\n2\n3\n4\n5\n6\n7\n8\n")));
        var (text, head) = await OpenAsync(s.Web, $"{s.Root}/edit/a.txt?branch=main");
        await s.Git.CommitAsync(s.Work, "a.txt", "0\n1\n2\n3\n4\n5\n6\n7\nSEKİZ\n", "araya giren");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main");
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(s, "a.txt", text.Replace("3", "üç"), head)).StatusCode);
        Assert.Equal("0\n1\n2\nüç\n4\n5\n6\n7\nSEKİZ\n", Encoding.UTF8.GetString(await ReadAsync(s, "a.txt")));

        // At the same place it is not saved, and what was typed is still there.
        var refused = await ReadPageAsync(await SaveAsync(s, "a.txt", text.Replace("8", "sekiz benim"), head));
        Assert.Contains("aynı yer değişti", refused);
        Assert.Contains("sekiz benim", refused);
    }

    [Fact]
    public async Task A_protected_branch_takes_it_as_a_pull_request()
    {
        using var s = await PrepareAsync("duzkural", ("a.txt", Utf8("bir\n")));
        await app.AddRuleAsync(s.Repo, "main");
        var rule = await app.WithServiceAsync((AppDbContext db) => db.BranchRules.Where(r => r.RepositoryId == s.Repo.Id).Select(r => r.Id).SingleAsync());
        await s.Web.PostAsync($"{s.Root}/settings", "SetRuleApprovals", ("ruleId", $"{rule}"), ("approvals", "0"));
        var (text, head) = await OpenAsync(s.Web, $"{s.Root}/edit/a.txt?branch=main");
        Assert.Contains("doğrudan commit edemezsiniz", await ReadPageAsync(await SaveAsync(s, "a.txt", "iki\n", head)));
        foreach (var bad in new[] { "", "main", "a..b", "x/*", "-x" })
        {
            Assert.Equal(HttpStatusCode.OK, (await SaveAsync(s, "a.txt", "iki\n", head, "pull", bad)).StatusCode);
        }

        var saved = await SaveAsync(s, "a.txt", "iki\n", head, "pull", "duzkural-duzenleme-1", "Düzelt");
        Assert.Equal("/duzkural/proje/pulls/new?branch=duzkural-duzenleme-1&into=main", saved.Headers.Location!.ToString());
        Assert.Contains("value=\"Düzelt\"", await s.Web.GetTextAsync(saved.Headers.Location.ToString()));
        Assert.Equal("bir\n", Encoding.UTF8.GetString(await ReadAsync(s, "a.txt")));
        Assert.Equal("iki\n", Encoding.UTF8.GetString(await ReadAsync(s, "a.txt", "duzkural-duzenleme-1")));
        Assert.Contains("value=\"duzkural-duzenleme-2\"", await s.Web.GetTextAsync($"{s.Root}/edit/a.txt?branch=main"));
    }

    [Fact]
    public async Task What_could_not_be_looked_at_in_time_is_not_saved()
    {
        using var s = await PrepareAsync("duzenyavas", ("a.txt", "bir\n"u8.ToArray()));
        var path = app.PathOf(s.Repo);
        var result = await app.WithServiceAsync<IServiceProvider, OpResult>(async services =>
        {
            var user = s.Repo.Owner;
            var hasty = new SecretScanner(services.GetRequiredService<GitRunner>()) { TimeLimit = TimeSpan.Zero };
            var found = (await services.GetRequiredService<JustGitNet.Access.AccessService>().FindAsync(user, s.Repo.Id))!;
            var branch = (await services.GetRequiredService<GitReader>().ListBranchesAsync(path)).Single(b => b.Name == "main");
            return await ActivatorUtilities.CreateInstance<JustGitNet.Repos.EditService>(services, hasty).SaveAsync(user, found, path, branch, branch.Tip, "a.txt", "başka\n", null, null);
        });
        Assert.Contains("bakılamadı", result.Message);
    }

    [Fact]
    public async Task Readers_cannot_and_secrets_are_not_saved()
    {
        using var s = await PrepareAsync("duzizin", ("a.txt", Utf8("bir\n")));
        await app.GrantAsync(s.Repo, await app.AddUserAsync("duzokur"), AccessLevel.Read);
        using var reader = await WebClient.LoggedInAsync(app, "duzokur");
        var (_, head) = await OpenAsync(s.Web, $"{s.Root}/edit/a.txt");
        Assert.DoesNotContain("/edit/", await reader.GetTextAsync($"{s.Root}/files/a.txt"));
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"{s.Root}/edit/a.txt")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(s, "a.txt", "x\n", head, web: reader)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(s, "a.txt", "x\n", head, "pull", "yeni", web: reader)).StatusCode);

        var objects = Directory.GetFiles(Path.Combine(app.PathOf(s.Repo), "objects"), "*", SearchOption.AllDirectories).Length;
        Assert.Contains("şifre ya da anahtar", await ReadPageAsync(await SaveAsync(s, "a.txt", "k = \"" + "gh" + "p_" + "aB3dE5fG7hJ9kL1mN3pQ5rS7tU9vW1xY3zA5" + "\"\n", head)));

        // Not even as something that no branch leads to.
        Assert.Equal(objects, Directory.GetFiles(Path.Combine(app.PathOf(s.Repo), "objects"), "*", SearchOption.AllDirectories).Length);
        Assert.Equal("bir\n", Encoding.UTF8.GetString(await ReadAsync(s, "a.txt")));
    }

    private static async Task<string> ReadPageAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }
}
