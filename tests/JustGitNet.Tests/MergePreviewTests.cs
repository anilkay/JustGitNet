using System.Net;
using JustGitNet.Git;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

/// <summary>A repository whose branches are in every relation to main that matters for a merge.</summary>
public sealed class MergeApp : AppFixture
{
    private GitClient _git = null!;

    public string RepoPath { get; private set; } = null!;

    public string Work { get; private set; } = null!;

    public WebClient Browser { get; private set; } = null!;

    /// <summary>The repository's files before any preview; another test may already have made the same one.</summary>
    public string[] FilesAtStart { get; private set; } = [];

    public string[] Files() => Directory.GetFiles(RepoPath, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

    public Task<string> GitAsync(params string[] args) => _git.DoAsync(Work, args);

    public Task<GitResult> TryGitAsync(params string[] args) => _git.RunAsync(Work, args);

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        var owner = await AddUserAsync("ali");
        var repo = await AddRepoAsync(owner, "proje");
        RepoPath = PathOf(repo);
        Browser = await WebClient.LoggedInAsync(this, "ali");
        _git = new GitClient(BaseAddress, "ali", TokenOf("ali"));
        Work = await _git.CloneAsync("ali", "proje");
        await GitAsync("config", "core.autocrlf", "false");

        await SaveAsync("ilk", ("a.txt", "bir\niki\nüç\n"), ("silinen.txt", "x\n"), ("resim.bin", "\0a"));
        await GitAsync("branch", "geride");
        await GitAsync("switch", "--quiet", "-c", "temiz");
        await SaveAsync("temiz 1", ("yeni.txt", "yeni\n"));
        await SaveAsync("temiz 2", ("a.txt", "bir\niki\nüç\ndört\n"));
        await GitAsync("switch", "--quiet", "-c", "çakışan/iş", "main");
        await SaveAsync("çakışan", ("b.txt", "DEV\n"), ("silinen.txt", "değişti\n"), ("resim.bin", "\0b"));
        await GitAsync("switch", "--quiet", "main");
        await GitAsync("rm", "--quiet", "silinen.txt");
        await SaveAsync("ana", ("b.txt", "ANA\n"), ("resim.bin", "\0c"));
        await GitAsync("switch", "--quiet", "-c", "ileride");
        await SaveAsync("ileri", ("ileri.txt", "ileri\n"));
        await GitAsync("switch", "--quiet", "-c", "aynısı", "geride");
        await GitAsync("rm", "--quiet", "silinen.txt");
        await SaveAsync("elle taşındı", ("b.txt", "ANA\n"), ("resim.bin", "\0c"));
        await GitAsync("switch", "--quiet", "--orphan", "kopuk");
        await SaveAsync("başka kök", ("k.txt", "k\n"));
        await GitAsync("push", "--quiet", "origin", "--all");
        FilesAtStart = Files();
    }

    private async Task SaveAsync(string message, params (string File, string Content)[] files)
    {
        foreach (var (file, content) in files)
        {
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

public class MergePreviewTests(MergeApp app) : IClassFixture<MergeApp>
{
    private GitReader Reader => app.Services.GetRequiredService<GitReader>();

    private static string Address(string branch, string into = "main") =>
        $"/ali/proje/merge-preview?branch={Uri.EscapeDataString(branch)}&into={Uri.EscapeDataString(into)}";

    private async Task<MergePreview> PreviewAsync(string branch, string into = "main")
    {
        var branches = await Reader.ListBranchesAsync(app.RepoPath);
        return await Reader.PreviewMergeAsync(app.RepoPath, branches.Single(b => b.Name == branch), branches.Single(b => b.Name == into));
    }

    [Fact]
    public async Task Shows_only_what_the_branch_would_bring()
    {
        var preview = await PreviewAsync("temiz");

        Assert.Equal((2, 1, true), (preview.Ahead, preview.Behind, preview.IsRelated));
        Assert.Empty(preview.Conflicts);
        Assert.Equal(["a.txt", "yeni.txt"], preview.Diff.Files.Select(file => file.Path)); // Not what main did meanwhile.
        Assert.Equal((2, 2, 0), (preview.Diff.FileCount, preview.Diff.Added, preview.Diff.Removed));
    }

    [Fact]
    public async Task Equals_what_a_real_merge_does()
    {
        var preview = await PreviewAsync("temiz");

        await app.GitAsync("switch", "--quiet", "--detach", "main");
        await app.GitAsync("merge", "--quiet", "--no-ff", "-m", "dene", "temiz");
        var id = await app.GitAsync("rev-parse", "HEAD");
        var real = await Reader.ReadDiffAsync(Path.Combine(app.Work, ".git"), new CommitDetail(
            new CommitInfo(id, "", DateTimeOffset.UnixEpoch, ""), [await app.GitAsync("rev-parse", "main")], ""));
        Assert.Equal(real.Files.SelectMany(file => file.Lines), preview.Diff.Files.SelectMany(file => file.Lines));
    }

    [Fact]
    public async Task Conflicts_are_named_with_their_reason()
    {
        var preview = await PreviewAsync("çakışan/iş");

        Assert.Equal(
            [("b.txt", ConflictKind.Content), ("resim.bin", ConflictKind.Binary), ("silinen.txt", ConflictKind.DeletedAndChanged)],
            preview.Conflicts.Select(conflict => (conflict.Path, conflict.Kind)));
        var lines = preview.Diff.Files.Single(file => file.Path == "b.txt").Lines.Select(line => line.Text);
        Assert.Contains("<<<<<<< main", lines);
        Assert.Contains(">>>>>>> çakışan/iş", lines);

        await app.GitAsync("switch", "--quiet", "--detach", "main");
        Assert.Equal(1, (await app.TryGitAsync("merge", "--no-commit", "çakışan/iş")).ExitCode);
        var real = await app.GitAsync("diff", "--name-only", "--diff-filter=U");
        await app.GitAsync("merge", "--abort");
        Assert.Equal(real.Split('\n'), preview.Conflicts.Select(conflict => conflict.Path));
    }

    [Fact]
    public async Task Nothing_to_merge_is_told_apart_from_no_change()
    {
        var merged = await PreviewAsync("geride");
        Assert.Equal((0, 1, 0), (merged.Ahead, merged.Behind, merged.Diff.FileCount));

        var same = await PreviewAsync("aynısı");
        Assert.Equal((1, 1, 0), (same.Ahead, same.Behind, same.Diff.FileCount));
        Assert.Empty(same.Conflicts);

        var ahead = await PreviewAsync("ileride");
        Assert.Equal((1, 0, 1), (ahead.Ahead, ahead.Behind, ahead.Diff.FileCount));
    }

    [Fact]
    public async Task Branches_without_a_common_commit_are_not_merged()
    {
        var preview = await PreviewAsync("kopuk");
        Assert.False(preview.IsRelated);
        Assert.Equal(0, preview.Diff.FileCount);
        Assert.Contains("ortak", await app.Browser.GetTextAsync(Address("kopuk")));
    }

    [Fact]
    public async Task Leaves_nothing_behind()
    {
        await PreviewAsync("çakışan/iş");
        await PreviewAsync("temiz");
        Assert.Equal(app.FilesAtStart, app.Files());
        Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), GitReader.TemporaryPrefix + "*"));
    }

    [Fact]
    public async Task Page_shows_the_change_and_offers_no_merge()
    {
        var html = await app.Browser.GetTextAsync(Address("temiz"));
        Assert.Contains("Conflict yok", html);
        Assert.Contains("2 commit", html);
        Assert.Contains("yeni.txt", html);
        Assert.Contains("dört", html);
        Assert.DoesNotContain("method=\"post\" action=\"/ali", html);
    }

    [Fact]
    public async Task Page_lists_conflicts()
    {
        var html = await app.Browser.GetTextAsync(Address("çakışan/iş"));
        Assert.Contains("Conflict var: 3 dosya", html);
        Assert.Contains("<<<<<<< main", html);
        Assert.DoesNotContain("Conflict yok", html);
    }

    [Fact]
    public async Task Page_says_when_there_is_nothing_to_merge()
    {
        Assert.Contains("zaten", await app.Browser.GetTextAsync(Address("geride")));
        Assert.Contains("aynı branch", await app.Browser.GetTextAsync(Address("main")));
    }

    [Fact]
    public async Task Without_names_the_newest_branch_goes_into_the_default_one()
    {
        var html = await app.Browser.GetTextAsync("/ali/proje/merge-preview");
        Assert.Matches("<option value=\"main\" selected=\"selected\">", html);
    }

    [Fact]
    public async Task Branch_list_leads_to_the_page()
    {
        var html = await app.Browser.GetTextAsync("/ali/proje/branches");
        Assert.Contains(Address("temiz").Split('&')[0], html);
        Assert.DoesNotContain("merge-preview?branch=main\"", html);
    }

    [Theory]
    [InlineData("yok", "main")]
    [InlineData("main", "yok")]
    [InlineData("--all", "main")]
    [InlineData("temiz~1", "main")]
    public async Task Unknown_branches_are_not_found(string branch, string into) =>
        Assert.Equal(HttpStatusCode.NotFound, (await app.Browser.GetAsync(Address(branch, into))).StatusCode);

    [Fact]
    public async Task Strangers_cannot_tell_that_it_exists()
    {
        await app.AddUserAsync("yabanci");
        using var browser = await WebClient.LoggedInAsync(app, "yabanci");
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(Address("temiz"))).StatusCode);
    }
}

public class EmptyRepoMergePreviewTests(AppFixture app) : IClassFixture<AppFixture>
{
    [Fact]
    public async Task Repository_without_two_branches_gets_an_explanation()
    {
        await app.AddRepoAsync(await app.AddUserAsync("ali"), "bos");
        using var browser = await WebClient.LoggedInAsync(app, "ali");
        Assert.Contains("en az iki branch", await browser.GetTextAsync("/ali/bos/merge-preview"));
    }
}
