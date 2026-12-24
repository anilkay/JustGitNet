using JustGitNet.Git;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

public class GitReaderTests(AppFixture app) : IClassFixture<AppFixture>, IDisposable
{
    private readonly GitClient _git = new(app.BaseAddress, "yazar", "unused");

    private GitReader Reader => app.Services.GetRequiredService<GitReader>();

    public void Dispose() => _git.Dispose();

    private async Task<string> NewRepoAsync()
    {
        var work = _git.NewFolder();
        await _git.DoAsync(work, "init", "--quiet");
        return work;
    }

    /// <summary>Writes history directly, much faster than one git commit after another.</summary>
    private async Task ImportAsync(string work, string stream) =>
        Assert.Equal(0, (await _git.RunWithInputAsync(work, stream, "fast-import", "--quiet")).ExitCode);

    private static string Commit(string branch, long time, string message, string extra = "") =>
        $"commit refs/heads/{branch}\ncommitter Yazar <y@example.com> {time} +0300\ndata {System.Text.Encoding.UTF8.GetByteCount(message)}\n{message}\n{extra}\n";

    [Fact]
    public async Task Commits_come_in_pages_of_fifty()
    {
        var work = await NewRepoAsync();
        await ImportAsync(work, string.Concat(Enumerable.Range(1, 120).Select(i => Commit("main", 1_700_000_000 + i, $"commit {i}"))));
        var path = Path.Combine(work, ".git");
        var tip = await _git.DoAsync(work, "rev-parse", "main");

        var pages = new List<CommitPage>();
        for (var page = 1; page <= 4; page++)
        {
            pages.Add(await Reader.ListCommitsAsync(path, tip, page));
        }

        Assert.Equal([50, 50, 20, 0], pages.Select(p => p.Items.Count));
        Assert.Equal([true, true, false, false], pages.Select(p => p.HasNext));
        Assert.Equal((await _git.DoAsync(work, "log", "--format=%H", "main")).Split('\n'), pages.SelectMany(p => p.Items).Select(c => c.Id));
        Assert.Equal(
            new CommitInfo(tip, "Yazar", DateTimeOffset.FromUnixTimeSeconds(1_700_000_120), "commit 120"), pages[0].Items[0]);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(25)]
    public async Task Exactly_full_page_has_no_next(int count)
    {
        var work = await NewRepoAsync();
        await ImportAsync(work, string.Concat(Enumerable.Range(1, count).Select(i => Commit("main", 1_700_000_000 + i, "x"))));
        var page = await Reader.ListCommitsAsync(Path.Combine(work, ".git"), await _git.DoAsync(work, "rev-parse", "main"), 1, count);
        Assert.Equal(count, page.Items.Count);
        Assert.False(page.HasNext);
    }

    [Fact]
    public async Task Merges_are_listed_as_git_lists_them()
    {
        var work = await NewRepoAsync();
        await ImportAsync(work,
            Commit("main", 1_700_000_001, "a") + Commit("yan", 1_700_000_002, "b", "from refs/heads/main\n")
            + Commit("main", 1_700_000_003, "c") + Commit("main", 1_700_000_004, "", "merge refs/heads/yan\n"));

        var page = await Reader.ListCommitsAsync(Path.Combine(work, ".git"), await _git.DoAsync(work, "rev-parse", "main"), 1);

        Assert.Equal(["", "c", "b", "a"], page.Items.Select(c => c.Subject));
        Assert.Equal((await _git.DoAsync(work, "log", "--format=%H", "main")).Split('\n'), page.Items.Select(c => c.Id));
    }

    [Fact]
    public async Task Graph_goes_on_across_pages()
    {
        var work = await NewRepoAsync();
        await ImportAsync(work,
            Commit("main", 1_700_000_001, "a") + Commit("yan", 1_700_000_002, "b", "from refs/heads/main\n")
            + Commit("main", 1_700_000_003, "c") + Commit("main", 1_700_000_004, "d", "merge refs/heads/yan\n"));
        var path = Path.Combine(work, ".git");
        var tip = await _git.DoAsync(work, "rev-parse", "main");

        var whole = (await Reader.ListCommitsAsync(path, tip, 1)).Graph;
        Assert.Equal([0, 0, 1, 0], whole.Select(row => row.Lane));
        Assert.Equal([true, false, false, false], whole.Select(row => row.IsMerge));

        // The second page knows that a line comes in from the first one.
        var second = (await Reader.ListCommitsAsync(path, tip, 2, pageSize: 2)).Graph;
        Assert.Equal(2, second.Count);
        Assert.Equal(whole.Skip(2).SelectMany(row => row.Lines), second.SelectMany(row => row.Lines));
    }

    [Fact]
    public async Task Graph_is_left_out_far_down_the_history()
    {
        var work = await NewRepoAsync();
        var count = GitReader.MaxGraphDepth + 2;
        await ImportAsync(work, string.Concat(Enumerable.Range(1, count).Select(i => Commit("main", 1_700_000_000 + i, "x"))));
        var path = Path.Combine(work, ".git");
        var tip = await _git.DoAsync(work, "rev-parse", "main");

        Assert.Single((await Reader.ListCommitsAsync(path, tip, GitReader.MaxGraphDepth + 1, pageSize: 1)).Graph);
        var beyond = await Reader.ListCommitsAsync(path, tip, GitReader.MaxGraphDepth + 2, pageSize: 1);
        Assert.Single(beyond.Items);
        Assert.Empty(beyond.Graph);
    }

    [Fact]
    public async Task Absurd_page_is_empty()
    {
        var work = await NewRepoAsync();
        await ImportAsync(work, Commit("main", 1_700_000_001, "a"));
        var page = await Reader.ListCommitsAsync(Path.Combine(work, ".git"), await _git.DoAsync(work, "rev-parse", "main"), int.MaxValue);
        Assert.Empty(page.Items);
        Assert.False(page.HasNext);
    }

    [Fact]
    public async Task Default_branch_comes_first_then_the_newest()
    {
        var work = await NewRepoAsync();
        await ImportAsync(work,
            Commit("main", 1_700_000_001, "ilk") + Commit("eski", 1_700_000_002, "eski iş\n\nayrıntı") + Commit("özellik/şifre", 1_700_000_003, "yeni iş"));

        var branches = await Reader.ListBranchesAsync(Path.Combine(work, ".git"));

        Assert.Equal(["main", "özellik/şifre", "eski"], branches.Select(b => b.Name));
        Assert.Equal([true, false, false], branches.Select(b => b.IsDefault));
        Assert.Equal(
            new BranchInfo("eski", await _git.DoAsync(work, "rev-parse", "eski"), "eski iş", DateTimeOffset.FromUnixTimeSeconds(1_700_000_002), false),
            branches[2]);
    }

    [Fact]
    public async Task Replaced_commits_are_shown_as_they_are()
    {
        var work = await NewRepoAsync();
        await ImportAsync(work, Commit("main", 1_700_000_001, "gerçek") + Commit("sahte", 1_700_000_002, "sahte"));
        await _git.DoAsync(work, "replace", "main", "sahte");
        var path = Path.Combine(work, ".git");

        var main = (await Reader.ListBranchesAsync(path)).Single(b => b.Name == "main");
        Assert.Equal("gerçek", main.Subject);
        Assert.Equal("gerçek", Assert.Single((await Reader.ListCommitsAsync(path, main.Tip, 1)).Items).Subject);
    }

    [Fact]
    public async Task Huge_messages_are_cut_before_they_reach_the_server()
    {
        var work = await NewRepoAsync();
        await ImportAsync(work, Commit("main", 1_700_000_001, new string('x', 20 * 1024 * 1024)));
        var path = Path.Combine(work, ".git");

        var branch = Assert.Single(await Reader.ListBranchesAsync(path));
        Assert.InRange(branch.Subject.Length, 100, 300);
        Assert.InRange(Assert.Single((await Reader.ListCommitsAsync(path, branch.Tip, 1)).Items).Subject.Length, 100, 300);

        // Whatever a command prints, only so much of it is ever kept.
        var runner = app.Services.GetRequiredService<GitRunner>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(["--git-dir", path, "log", "--format=%s"]));
    }

    [Fact]
    public async Task Empty_repository_has_no_branches() =>
        Assert.Empty(await Reader.ListBranchesAsync(Path.Combine(await NewRepoAsync(), ".git")));
}
