using System.Net;
using JustGitNet.Data;
using JustGitNet.Git;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

public sealed class PullSolveTests(AppFixture app) : IClassFixture<AppFixture>
{
    private sealed record Setup(string Name, Repository Repo, GitClient Git, string Work, WebClient Web) : IDisposable
    {
        public string Page => $"/{Name}/proje/pulls/1";

        public void Dispose()
        {
            Git.Dispose();
            Web.Dispose();
        }
    }

    private const string Base = "1\n2\n3\n4\n5\n6\n7\n8\n9\n10\n11\n";

    /// <summary>Pull request #1 from "yeni" into main. Both have changed a.txt after the first commit.</summary>
    private async Task<Setup> PrepareAsync(string name, string onMain, string onSource, string start = Base)
    {
        var user = await app.AddUserAsync(name);
        var repo = await app.AddRepoAsync(user, "proje");
        var git = new GitClient(app.BaseAddress, name, app.TokenOf(name));
        var work = await git.CloneAsync(name, "proje");
        await git.DoAsync(work, "config", "core.autocrlf", "false");
        await git.CommitAsync(work, "a.txt", start, "ilk");
        await git.DoAsync(work, "switch", "-q", "-c", "yeni");
        await git.CommitAsync(work, "a.txt", onSource, "yeni taraf");
        await git.DoAsync(work, "switch", "-q", "main");
        await git.CommitAsync(work, "a.txt", onMain, "main taraf");
        await git.DoAsync(work, "push", "-q", "origin", "main");
        await git.DoAsync(work, "push", "-q", "origin", "yeni");
        var web = await WebClient.LoggedInAsync(app, name);
        await web.PostAsync($"/{name}/proje/pulls/new?branch=yeni&into=main", "", ("title", "Çözülecek"));
        return new Setup(name, repo, git, work, web);
    }

    private static async Task<HttpResponseMessage> SolveAsync(Setup s, WebClient? web = null, params (string Pick, string Own)[] picks)
    {
        List<(string, string)> form = [("head", await s.Git.DoAsync(s.Work, "rev-parse", "yeni")), ("into", await s.Git.DoAsync(s.Work, "rev-parse", "main"))];
        foreach (var (i, (pick, own)) in picks.Index())
        {
            form.AddRange([($"pick{i}", pick), ($"own{i}", own.Replace("\n", "\r\n"))]);
        }

        return await (web ?? s.Web).PostAsync($"{s.Page}/solve", "", [.. form]);
    }

    private async Task<string> GitAsync(Setup s, params string[] args) =>
        (await app.Services.GetRequiredService<GitRunner>().RunAsync(["--git-dir", app.PathOf(s.Repo), .. args])).Output;

    [Fact]
    public async Task Each_conflict_gets_its_answer()
    {
        // Git makes one of two conflicts with three lines or fewer between them, so here are four.
        using var s = await PrepareAsync(
            "cozhepsi", onMain: "bir\n2\n3\n4\n5\naltı\n7\n8\n9\n10\nonbir\n", onSource: "BIR\n2\n3\n4\n5\nALTI\n7\n8\n9\n10\nONBIR\n");
        Assert.Contains("/pulls/1/solve\">Burada çöz", await s.Web.GetTextAsync(s.Page));
        var page = await s.Web.GetTextAsync($"{s.Page}/solve");
        Assert.Contains("1 dosyada 3 conflict var", page);
        Assert.Contains("<legend>3 / 3</legend>", page);
        Assert.DoesNotContain("<<<<", page);

        // All or nothing, and what was chosen stays chosen.
        var half = await SolveAsync(s, null, ("target", ""), ("own", "elle\n"), ("", ""));
        page = await WebClient.TextAsync(half);
        Assert.Contains("Her conflict için bir seçim yapın", page);
        Assert.Contains("elle\n</textarea>", page);

        var before = (await GitAsync(s, "rev-parse", "main", "yeni")).Trim().Split('\n');
        Assert.Equal(HttpStatusCode.Redirect, (await SolveAsync(s, null, ("target", ""), ("both", ""), ("own", "11\nson"))).StatusCode);
        Assert.Equal("bir\n2\n3\n4\n5\naltı\nALTI\n7\n8\n9\n10\n11\nson\n", await GitAsync(s, "show", "yeni:a.txt"));
        Assert.Equal($"{before[1]} {before[0]}|cozhepsi|Merge branch 'main' into yeni (#1)", (await GitAsync(s, "log", "-1", "--format=%P|%an|%s", "yeni")).Trim());
        Assert.Equal(before[0], (await GitAsync(s, "rev-parse", "main")).Trim());

        page = await s.Web.GetTextAsync(s.Page);
        Assert.Contains("Conflict yok", page);
        Assert.Contains("Burada çözülecek bir conflict yok", await s.Web.GetTextAsync($"{s.Page}/solve"));
        await s.Web.PostAsync(s.Page, "Merge", ("head", (await GitAsync(s, "rev-parse", "yeni")).Trim()), ("way", "merge"));
        Assert.Contains("Merge edildi", await s.Web.GetTextAsync(s.Page));
        Assert.Equal(1, await app.WithServiceAsync((AppDbContext db) => db.PushedRefs.CountAsync(r => r.Push.RepositoryId == s.Repo.Id && r.RefName == "refs/heads/yeni" && r.Push.PullNumber == 1)));
    }

    [Fact]
    public async Task The_kind_of_line_breaks_is_kept()
    {
        using var s = await PrepareAsync("cozcrlf", "1\r\niki\r\n3\r\n", "1\r\nIKI\r\n3\r\n", "1\r\n2\r\n3\r\n");
        Assert.Equal(HttpStatusCode.Redirect, (await SolveAsync(s, null, ("own", "x\ny\n"))).StatusCode);
        Assert.Equal("1\r\nx\r\ny\r\n3\r\n", await GitAsync(s, "show", "yeni:a.txt"));
    }

    [Fact]
    public async Task Only_who_may_push_solves_and_only_what_is_there()
    {
        using var s = await PrepareAsync("cozizin", "bir\n", "iki\n", "sifir\n");
        await app.GrantAsync(s.Repo, await app.AddUserAsync("cozokur"), AccessLevel.Read);
        using var reader = await WebClient.LoggedInAsync(app, "cozokur");
        Assert.DoesNotContain("Burada çöz", await reader.GetTextAsync(s.Page));
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"{s.Page}/solve")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SolveAsync(s, reader, ("both", ""))).StatusCode);
        Assert.Contains("şifre ya da anahtar", await WebClient.TextAsync(await SolveAsync(s, null, ("own", "k = \"" + "gh" + "p_" + "aB3dE5fG7hJ9kL1mN3pQ5rS7tU9vW1xY3zA5" + "\"\n"))));

        // The branch moves on while somebody chooses.
        var old = await s.Git.DoAsync(s.Work, "rev-parse", "main");
        await s.Git.CommitAsync(s.Work, "a.txt", "baska\n", "main yine");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main");
        var late = await s.Web.PostAsync($"{s.Page}/solve", "", ("head", await s.Git.DoAsync(s.Work, "rev-parse", "yeni")), ("into", old), ("pick0", "both"), ("own0", ""));
        Assert.Contains("yeni commit geldi", await WebClient.TextAsync(late));
        Assert.Equal("iki\n", await GitAsync(s, "show", "yeni:a.txt"));
    }

    [Fact]
    public async Task A_deleted_file_is_left_to_git()
    {
        using var s = await PrepareAsync("cozsilinen", "bir\n", "iki\n", "sifir\n");
        await s.Git.DoAsync(s.Work, "rm", "-q", "a.txt");
        await s.Git.DoAsync(s.Work, "commit", "-q", "-m", "sil");
        await s.Git.DoAsync(s.Work, "push", "-q", "origin", "main");
        Assert.DoesNotContain("Burada çöz", await s.Web.GetTextAsync(s.Page));
        Assert.Contains("Burada çözülecek bir conflict yok", await s.Web.GetTextAsync($"{s.Page}/solve"));
    }

    [Theory]
    [InlineData("a\n<<<<<<< T\nx\n=======\ny\n>>>>>>> S\nb\n", "a\n[x\n|y\n]b\n")]
    [InlineData("<<<<<<< T:eski.txt\r\n=======\r\ny\r\n>>>>>>> S:yeni.txt\r\n", "[|y\r\n]")]
    [InlineData("<<<<<<< baska\n<<<<<<< T\nx\n=======\n>>>>>>> S\n=======\n", "<<<<<<< baska\n[x\n|]=======\n")]
    [InlineData("<<<<<<< T\nx\n=======\n=======\ny\n>>>>>>> S\n", null)]
    [InlineData("<<<<<<< T\nx\n=======\ny\n", null)]
    [InlineData("<<<<<<< T\nx\n=======\nsahte\n>>>>>>> S\ndaha\n=======\ny\n>>>>>>> S\nb\n", null)]
    [InlineData(">>>>>>> S\n<<<<<<< T\nx\n=======\ny\n>>>>>>> S\n", null)]
    [InlineData("a\n", null)]
    [InlineData("a\n<<<<<<< T\nb\n<<<<<<< T\n1\n=======\n2\n>>>>>>> S\n", null)]
    [InlineData("<<<<<<< T\n1\n<<<<<<< T\n=======\n2\n>>>>>>> S\n", null)]
    public void Marks_are_told_from_the_text(string text, string? expected)
    {
        var found = ConflictSolver.Parse(text, "T", "S");
        Assert.Equal(expected, found is var (plain, conflicts)
            ? string.Concat(plain.Select((part, i) => i < conflicts.Count ? $"{part}[{conflicts[i].Target}|{conflicts[i].Source}]" : part))
            : null);
    }
}
