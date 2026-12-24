using System.Net;
using JustGitNet.Git;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

/// <summary>A repository where main already has one commit of a branch, under another id.</summary>
public sealed class CherryApp : AppFixture
{
    private GitClient _git = null!;

    public string RepoPath { get; private set; } = null!;

    public string Work { get; private set; } = null!;

    public WebClient Browser { get; private set; } = null!;

    public string[] FilesAtStart { get; private set; } = [];

    public string[] Files() => Directory.GetFiles(RepoPath, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

    public Task<string> GitAsync(params string[] args) => _git.DoAsync(Work, args);

    public Task<GitResult> TryGitAsync(params string[] args) => _git.RunAsync(Work, args);

    /// <summary>The id of the only commit with this message on a branch.</summary>
    public Task<string> IdAsync(string subject, string branch = "iş/1") => GitAsync("log", "--format=%H", $"--grep=^{subject}$", branch);

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        var repo = await AddRepoAsync(await AddUserAsync("ali"), "proje");
        RepoPath = PathOf(repo);
        Browser = await WebClient.LoggedInAsync(this, "ali");
        _git = new GitClient(BaseAddress, "ali", TokenOf("ali"));
        Work = await _git.CloneAsync("ali", "proje");
        await GitAsync("config", "core.autocrlf", "false");

        await SaveAsync("ilk", ("a.txt", "bir\niki\nüç\n"), ("silinen.txt", "x\n"));
        await GitAsync("switch", "--quiet", "-c", "yan");
        await SaveAsync("yan iş", ("yan.txt", "yan\n"));
        await GitAsync("switch", "--quiet", "-c", "iş/1", "main");
        await SaveAsync("alınan", ("x.txt", "x\n"));
        await SaveAsync("temiz", ("y.txt", "y\n"));
        await SaveAsync("çakışan", ("a.txt", "bir\nDEV\nüç\n"), ("silinen.txt", "değişti\n"));
        await GitAsync("merge", "--quiet", "--no-ff", "-m", "birleşme", "yan");
        await GitAsync("switch", "--quiet", "main");
        await GitAsync("rm", "--quiet", "silinen.txt");
        await SaveAsync("ana", ("a.txt", "bir\nANA\nüç\n"));
        await GitAsync("cherry-pick", await IdAsync("alınan"));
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

public class CherryTests(CherryApp app) : IClassFixture<CherryApp>
{
    private GitReader Reader => app.Services.GetRequiredService<GitReader>();

    private static string ListAddress(string branch, string into = "main") =>
        $"/ali/proje/cherry?branch={Uri.EscapeDataString(branch)}&into={Uri.EscapeDataString(into)}";

    private static string PickAddress(string id, string into = "main") => $"/ali/proje/cherry-pick/{id}?into={Uri.EscapeDataString(into)}";

    private async Task<BranchInfo> BranchAsync(string name) => (await Reader.ListBranchesAsync(app.RepoPath)).Single(b => b.Name == name);

    private async Task<PickPreview> PickAsync(string id, string into = "main")
    {
        var commit = await Reader.FindCommitAsync(app.RepoPath, id);
        return await Reader.PreviewPickAsync(app.RepoPath, commit!, await BranchAsync(into));
    }

    [Theory]
    [InlineData("iş/1", "main")]
    [InlineData("main", "iş/1")]
    [InlineData("yan", "iş/1")]
    [InlineData("kopuk", "main")]
    public async Task Missing_commits_are_those_git_cherry_names(string branch, string into)
    {
        var missing = await Reader.ListMissingAsync(app.RepoPath, await BranchAsync(branch), await BranchAsync(into));

        var real = (await app.GitAsync("cherry", into, branch)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(real.Order(), missing.Items.Select(item => $"{(item.IsTaken ? '-' : '+')} {item.Info.Id}").Order());
        Assert.False(missing.HasMore);
    }

    [Fact]
    public async Task Missing_commits_come_newest_first_and_end_at_the_limit()
    {
        var missing = await Reader.ListMissingAsync(app.RepoPath, await BranchAsync("iş/1"), await BranchAsync("main"));
        Assert.Equal("alınan", Assert.Single(missing.Items, item => item.IsTaken).Info.Subject);
        var subjects = missing.Items.Select(item => item.Info.Subject).ToList();
        Assert.True(subjects.IndexOf("çakışan") < subjects.IndexOf("temiz") && subjects.IndexOf("temiz") < subjects.IndexOf("alınan"));

        var cut = await Reader.ListMissingAsync(app.RepoPath, await BranchAsync("iş/1"), await BranchAsync("main"), limit: 2);
        Assert.Equal((2, true), (cut.Items.Count, cut.HasMore));
        Assert.Equal(subjects.Take(2), cut.Items.Select(item => item.Info.Subject));
    }

    [Theory]
    [InlineData("temiz", "iş/1")]
    [InlineData("birleşme", "iş/1", "-m", "1")]
    [InlineData("başka kök", "kopuk")]
    public async Task Equals_what_a_real_cherry_pick_does(string subject, string branch, params string[] options)
    {
        var id = await app.IdAsync(subject, branch);
        var preview = await PickAsync(id);

        await app.GitAsync("switch", "--quiet", "--detach", "main");
        await app.GitAsync(["cherry-pick", .. options, id]);
        var real = await Reader.ReadDiffAsync(Path.Combine(app.Work, ".git"), new CommitDetail(
            new CommitInfo(await app.GitAsync("rev-parse", "HEAD"), "", DateTimeOffset.UnixEpoch, ""), [await app.GitAsync("rev-parse", "main")], ""));
        Assert.Empty(preview.Conflicts);
        Assert.Equal(1, preview.Diff.FileCount); // Only what this commit changed, not those before it.
        Assert.Equal(real.Files.Select(file => file.Path), preview.Diff.Files.Select(file => file.Path));
        Assert.Equal(real.Files.SelectMany(file => file.Lines), preview.Diff.Files.SelectMany(file => file.Lines));
    }

    [Fact]
    public async Task Conflicts_are_those_of_a_real_cherry_pick()
    {
        var id = await app.IdAsync("çakışan");
        var preview = await PickAsync(id);

        Assert.Equal(
            [("a.txt", ConflictKind.Content), ("silinen.txt", ConflictKind.DeletedAndChanged)],
            preview.Conflicts.Select(conflict => (conflict.Path, conflict.Kind)));
        var lines = preview.Diff.Files.Single(file => file.Path == "a.txt").Lines.Select(line => line.Text).ToList();
        Assert.Contains("<<<<<<< main", lines);
        Assert.Contains($">>>>>>> {id[..7]}", lines);

        await app.GitAsync("switch", "--quiet", "--detach", "main");
        Assert.Equal(1, (await app.TryGitAsync("cherry-pick", id)).ExitCode);
        var real = await app.GitAsync("diff", "--name-only", "--diff-filter=U");
        await app.GitAsync("cherry-pick", "--abort");
        Assert.Equal(real.Split('\n'), preview.Conflicts.Select(conflict => conflict.Path));
    }

    [Fact]
    public async Task Taking_a_commit_a_second_time_changes_nothing()
    {
        var preview = await PickAsync(await app.IdAsync("alınan"));
        Assert.Empty(preview.Conflicts);
        Assert.Equal(0, preview.Diff.FileCount);
    }

    [Fact]
    public async Task Leaves_nothing_behind()
    {
        await PickAsync(await app.IdAsync("çakışan"));
        await PickAsync(await app.IdAsync("temiz"));
        await PickAsync(await app.IdAsync("başka kök", "kopuk"));
        Assert.Equal(app.FilesAtStart, app.Files());
        await TestFiles.AssertNoPreviewFoldersAsync();
    }

    [Fact]
    public async Task List_page_marks_what_is_already_taken()
    {
        var html = await app.Browser.GetTextAsync(ListAddress("iş/1"));
        Assert.Contains("3 commit eksik", html);
        Assert.Contains("1 commit zaten alınmış", html);
        Assert.Contains(PickAddress(await app.IdAsync("temiz")), html);
        Assert.DoesNotContain(PickAddress(await app.IdAsync("alınan")), html);
        Assert.DoesNotContain("birleşme", html);
    }

    [Fact]
    public async Task List_page_says_when_nothing_is_missing()
    {
        Assert.Contains("Eksik commit yok", await app.Browser.GetTextAsync(ListAddress("yan", "iş/1")));
        Assert.Contains("aynı branch", await app.Browser.GetTextAsync(ListAddress("main")));
    }

    [Fact]
    public async Task Pick_page_shows_the_change_and_the_commands()
    {
        var id = await app.IdAsync("temiz");
        var html = await app.Browser.GetTextAsync(PickAddress(id));
        Assert.Contains("Conflict yok", html);
        Assert.Contains("y.txt", html);
        Assert.Contains("git switch main", html);
        Assert.Contains($"git cherry-pick {id}\ngit push</code>", html.ReplaceLineEndings("\n"));
        Assert.DoesNotContain("method=\"post\" action=\"/ali", html);

        // Git refuses a merge without being told which side to compare with.
        var merge = await app.IdAsync("birleşme");
        Assert.Contains($"git cherry-pick -m 1 {merge}", await app.Browser.GetTextAsync(PickAddress(merge)));
    }

    [Fact]
    public async Task Pick_page_tells_conflict_taken_and_present_apart()
    {
        var conflict = await app.Browser.GetTextAsync(PickAddress(await app.IdAsync("çakışan")));
        Assert.Contains("Conflict var: 2 dosya", conflict);
        Assert.Matches(@"git cherry-pick \w{40}\n# .*\ngit add \.\ngit cherry-pick --continue\ngit push</code>", conflict.ReplaceLineEndings("\n"));

        var taken = await app.Browser.GetTextAsync(PickAddress(await app.IdAsync("alınan")));
        Assert.Contains("Değişecek bir şey yok", taken);
        Assert.DoesNotContain("git cherry-pick", taken.Split("</aside>")[^1]);

        var present = await app.Browser.GetTextAsync(PickAddress(await app.IdAsync("temiz"), "iş/1"));
        Assert.Contains("zaten iş/1 içinde", present);
        Assert.DoesNotContain("Conflict yok", present);
    }

    [Fact]
    public async Task Without_a_name_the_first_branch_that_lacks_the_commit_is_chosen()
    {
        // The default branch has it, and comes first in the list.
        var html = await app.Browser.GetTextAsync($"/ali/proje/cherry-pick/{await app.IdAsync("ana", "main")}");
        Assert.DoesNotContain("<option value=\"main\" selected", html);
        Assert.DoesNotContain("zaten", html.Split("</aside>")[^1]);
        Assert.Matches("<option value=\"main\" selected", await app.Browser.GetTextAsync($"/ali/proje/cherry-pick/{await app.IdAsync("temiz")}"));
    }

    [Fact]
    public async Task Pages_lead_to_each_other()
    {
        var id = await app.IdAsync("temiz");
        Assert.Contains($"/ali/proje/cherry-pick/{id}", await app.Browser.GetTextAsync($"/ali/proje/commit/{id}"));
        Assert.Contains(ListAddress("iş/1"), await app.Browser.GetTextAsync(ListAddress("iş/1").Replace("/cherry?", "/merge-preview?")));
        Assert.Contains(ListAddress("iş/1").Replace("/cherry?", "/merge-preview?"), await app.Browser.GetTextAsync(ListAddress("iş/1")));
    }

    [Theory]
    [InlineData("cherry?branch=yok")]
    [InlineData("cherry?into=--all")]
    [InlineData("cherry-pick/main")]
    [InlineData("cherry-pick/--all")]
    [InlineData("cherry-pick/0123456789012345678901234567890123456789")]
    [InlineData("cherry-pick/{id}?into=yok")]
    [InlineData("cherry-pick/{id}?into=--all")]
    public async Task Unknown_names_are_not_found(string address)
    {
        var path = "/ali/proje/" + address.Replace("{id}", await app.IdAsync("temiz"));
        Assert.Equal(HttpStatusCode.NotFound, (await app.Browser.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Strangers_cannot_tell_that_it_exists()
    {
        await app.AddUserAsync("yabanci");
        using var browser = await WebClient.LoggedInAsync(app, "yabanci");
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(ListAddress("iş/1"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(PickAddress(await app.IdAsync("temiz")))).StatusCode);
    }
}
