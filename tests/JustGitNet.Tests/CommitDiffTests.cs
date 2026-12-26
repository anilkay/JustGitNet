using JustGitNet.Git;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

public class CommitDiffTests(AppFixture app) : IClassFixture<AppFixture>, IAsyncLifetime
{
    private readonly GitClient _git = new(app.BaseAddress, "yazar", "unused");
    private string _work = null!;

    private GitReader Reader => app.Services.GetRequiredService<GitReader>();

    private string Repo => Path.Combine(_work, ".git");

    public async Task InitializeAsync()
    {
        _work = _git.NewFolder();
        await _git.DoAsync(_work, "init", "--quiet");
        await _git.DoAsync(_work, "config", "core.autocrlf", "false");
    }

    public Task DisposeAsync()
    {
        _git.Dispose();
        return Task.CompletedTask;
    }

    private void Write(string file, string content)
    {
        var path = Path.Combine(_work, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private async Task<string> SaveAsync(params string[] message)
    {
        await _git.DoAsync(_work, "add", "--all");
        await _git.DoAsync(_work, ["commit", "--quiet", "--allow-empty", .. message.SelectMany(m => new[] { "-m", m })]);
        return await _git.DoAsync(_work, "rev-parse", "HEAD");
    }

    private async Task<CommitDiff> DiffAsync(string id) =>
        await Reader.ReadDiffAsync(Repo, (await Reader.FindCommitAsync(Repo, id))!);

    private static string Show(FileDiff file) => string.Join('\n', file.Lines.Select(line => line.Kind switch
    {
        DiffLineKind.Added => $"+{line.New} {line.Text}",
        DiffLineKind.Removed => $"-{line.Old} {line.Text}",
        DiffLineKind.Context => $"={line.Old},{line.New} {line.Text}",
        _ => $"@ {line.Text}",
    }));

    [Fact]
    public async Task Message_and_parents_are_read()
    {
        var first = await SaveAsync("ilk");
        var second = await SaveAsync("Başlık", "Uzun açıklama.\n\n  girintili satır");

        var commit = (await Reader.FindCommitAsync(Repo, second))!;
        Assert.Equal("Başlık", commit.Info.Subject);
        Assert.Equal("Uzun açıklama.\n\n  girintili satır", commit.Body);
        Assert.Equal([first], commit.Parents);
        Assert.Equal("", (await Reader.FindCommitAsync(Repo, first))!.Body);
    }

    [Fact]
    public async Task Changed_lines_carry_their_numbers()
    {
        Write("a.txt", "bir\niki\nüç\n");
        await SaveAsync("ilk");
        Write("a.txt", "bir\nİKİ\nüç\ndört\n");
        var diff = await DiffAsync(await SaveAsync("ikinci"));

        var file = Assert.Single(diff.Files);
        Assert.Equal(("a.txt", FileChange.Modified, 2, 1), (file.Path, file.Change, file.Added, file.Removed));
        Assert.Equal("@ @@ -1,3 +1,4 @@\n=1,1 bir\n-2 iki\n+2 İKİ\n=3,3 üç\n+4 dört", Show(file));
        Assert.Equal((1, 2, 1, false), (diff.FileCount, diff.Added, diff.Removed, diff.IsCut));
    }

    [Fact]
    public async Task First_commit_shows_everything_as_new()
    {
        Write("klasör/şifre notları.txt", "x\n");
        var file = Assert.Single((await DiffAsync(await SaveAsync("ilk"))).Files);
        Assert.Equal(("klasör/şifre notları.txt", FileChange.Added), (file.Path, file.Change));
        Assert.Equal("@ @@ -0,0 +1 @@\n+1 x", Show(file));
    }

    [Fact]
    public async Task Deleted_renamed_empty_and_binary_files_are_told_apart()
    {
        Write("eski ad.txt", string.Concat(Enumerable.Range(1, 30).Select(i => $"satır {i}\n")));
        Write("silinecek.txt", "x\n");
        await SaveAsync("ilk");
        File.Move(Path.Combine(_work, "eski ad.txt"), Path.Combine(_work, "yeni ad.txt"));
        File.Delete(Path.Combine(_work, "silinecek.txt"));
        Write("boş b.txt", "");
        File.WriteAllBytes(Path.Combine(_work, "resim b.png"), [1, 0, 2, 0]);
        var files = (await DiffAsync(await SaveAsync("ikinci"))).Files.ToDictionary(file => file.Path);

        Assert.Equal(["boş b.txt", "resim b.png", "silinecek.txt", "yeni ad.txt"], files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal((FileChange.Renamed, "eski ad.txt"), (files["yeni ad.txt"].Change, files["yeni ad.txt"].OldPath));
        Assert.Equal(FileChange.Deleted, files["silinecek.txt"].Change);
        Assert.Equal((FileChange.Added, false), (files["boş b.txt"].Change, files["boş b.txt"].IsBinary));
        Assert.True(files["resim b.png"].IsBinary);
    }

    [Fact]
    public async Task Lines_that_look_like_headers_are_content()
    {
        Write("a.sql", "-- eski\ndiff --git a/x b/x\n");
        await SaveAsync("ilk");
        Write("a.sql", "++ yeni\n@@ -1 +1 @@\n");
        var file = Assert.Single((await DiffAsync(await SaveAsync("ikinci"))).Files);
        Assert.Equal("@ @@ -1,2 +1,2 @@\n-1 -- eski\n-2 diff --git a/x b/x\n+1 ++ yeni\n+2 @@ -1 +1 @@", Show(file));
    }

    [Fact]
    public async Task Merge_shows_what_it_brought()
    {
        Write("a.txt", "a\n");
        await SaveAsync("ilk");
        await _git.DoAsync(_work, "branch", "-M", "main");
        await _git.DoAsync(_work, "switch", "--quiet", "-c", "yan");
        Write("yan.txt", "yan\n");
        await SaveAsync("yan");
        await _git.DoAsync(_work, "switch", "--quiet", "main");
        Write("ana.txt", "ana\n");
        await SaveAsync("ana");
        await _git.DoAsync(_work, "merge", "--quiet", "--no-ff", "-m", "birleştir", "yan");
        var id = await _git.DoAsync(_work, "rev-parse", "HEAD");

        Assert.Equal(2, (await Reader.FindCommitAsync(Repo, id))!.Parents.Count);
        Assert.Equal("yan.txt", Assert.Single((await DiffAsync(id)).Files).Path);
    }

    [Fact]
    public async Task Long_file_is_cut_but_the_next_one_is_still_shown()
    {
        Write("a.txt", string.Concat(Enumerable.Range(1, 3000).Select(i => $"{i}\n")));
        Write("b.txt", "b\n");
        var diff = await DiffAsync(await SaveAsync("ilk"));

        Assert.Equal((2, 3001), (diff.FileCount, diff.Added));
        Assert.Equal(["a.txt", "b.txt"], diff.Files.Select(file => file.Path));
        Assert.Equal((true, 3000, CommitDiff.MaxFileLines), (diff.Files[0].IsCut, diff.Files[0].Added, diff.Files[0].Lines.Count));
        Assert.False(diff.Files[1].IsCut);
        Assert.False(diff.IsCut);
    }

    [Fact]
    public async Task Huge_change_is_cut_instead_of_filling_the_memory()
    {
        // About 45 MB of text in files that are each small enough to be compared.
        var content = string.Concat(Enumerable.Repeat(new string('x', 99) + "\n", 9_000));
        for (var i = 0; i < 50; i++)
        {
            Write($"{i:00}.txt", $"{i}\n{content}");
        }

        var diff = await DiffAsync(await SaveAsync("ilk"));
        Assert.True(diff.IsCut);
        Assert.Equal(50, diff.FileCount);
        Assert.InRange(diff.Files.Sum(file => file.Lines.Count), 1, CommitDiff.MaxLines);
    }

    [Fact]
    public async Task Very_long_lines_and_very_large_files_stay_small()
    {
        Write("uzun.txt", new string('x', 100_000) + "\nson\n");
        Write("büyük.txt", new string('y', 3 * 1024 * 1024));
        var files = (await DiffAsync(await SaveAsync("ilk"))).Files.ToDictionary(file => file.Path);

        Assert.InRange(files["uzun.txt"].Lines[1].Text.Length, 100, 1100);
        Assert.Equal("son", files["uzun.txt"].Lines[2].Text);
        Assert.True(files["büyük.txt"].IsBinary);
    }

    [Fact]
    public async Task Strange_names_are_read_as_they_are()
    {
        Write("a.txt", "bir\n");
        await SaveAsync("ilk");
        var blob = await _git.DoAsync(_work, "rev-parse", "HEAD:a.txt");
        string[] names = ["ş \"tırnak\".txt", "sekme\tlı ğ.txt", "satır\nsonu.txt", "çan\u0007.txt"];
        var runner = app.Services.GetRequiredService<GitRunner>();
        var index = await runner.RunAsync(["--git-dir", Repo, "-c", "core.protectNTFS=false", "update-index", "-z", "--index-info"], input: string.Concat(names.Select(n => $"100644 {blob}\t{n}\0")));
        Assert.True(index.ExitCode == 0, index.Error);
        var tree = (await runner.RunAsync(["--git-dir", Repo, "-c", "core.protectNTFS=false", "write-tree"])).Output.Trim();
        var commit = await _git.DoAsync(_work, "commit-tree", "-p", "HEAD", "-m", "adlar", tree);
        await _git.DoAsync(_work, "branch", "adlar", commit);

        Assert.Equal(names.Order(StringComparer.Ordinal), (await DiffAsync(commit)).Files.Select(f => f.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Pages_beyond_all_reason_are_empty()
    {
        // Git is not even asked: there is no such folder.
        var page = await Reader.ListCommitsAsync(Path.Combine(_work, "yok"), new string('0', 40), 1_000_000);
        Assert.Empty(page.Items);
        Assert.False(page.HasNext);
    }

    [Fact]
    public async Task Only_commits_that_can_be_cloned_are_found()
    {
        Write("a.txt", "gizli\n");
        await SaveAsync("ilk");
        var secret = await SaveAsync("geri alınacak");
        var tree = await _git.DoAsync(_work, "rev-parse", "HEAD^{tree}");
        await _git.DoAsync(_work, "commit", "--quiet", "--amend", "--allow-empty", "-m", "yerine gelen");
        var tagged = await SaveAsync("etiketli");
        await _git.DoAsync(_work, "tag", "v1");
        await _git.DoAsync(_work, "reset", "--quiet", "--hard", "HEAD~1");

        Assert.Null(await Reader.FindCommitAsync(Repo, secret));
        Assert.NotNull(await Reader.FindCommitAsync(Repo, tagged));
        foreach (var id in new[] { tree, new string('0', 40), "HEAD", "--all", "", tagged[..7], tagged.ToUpperInvariant() })
        {
            Assert.Null(await Reader.FindCommitAsync(Repo, id));
        }
    }
}
