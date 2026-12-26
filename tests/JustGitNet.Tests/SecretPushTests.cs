using Microsoft.Extensions.Logging.Abstractions;
using JustGitNet.Data;
using JustGitNet.Git;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

public class SecretPushTests(AppFixture app) : IClassFixture<AppFixture>, IDisposable
{
    private const string Bypass = "sifre-degil";
    private static readonly string Token = "jgn" + "_" + "aB3dE5fG7hJ9kL2mN4pQ6rS8tU1vW3xY5zA7bC9d";

    private readonly List<GitClient> _clients = [];

    public void Dispose() => _clients.ForEach(client => client.Dispose());

    private async Task<(Repository Repo, GitClient Git, string Work)> NewWorldAsync()
    {
        var user = await app.AddUserAsync("s" + Guid.NewGuid().ToString("N")[..8]);
        var repo = await app.AddRepoAsync(user, "proje");
        var git = new GitClient(app.BaseAddress, user.Username, app.TokenOf(user.Username));
        _clients.Add(git);
        var work = await git.CloneAsync(user.Username, "proje");
        await git.CommitAsync(work, "a.txt", "1\n", "ilk");
        await git.DoAsync(work, "push", "--quiet", "origin", "main");
        return (repo, git, work);
    }

    private Task<List<Push>> PushesAsync(Repository repo) => app.WithServiceAsync((AppDbContext db) =>
        db.Pushes.AsNoTracking().Include(p => p.Refs).Where(p => p.RepositoryId == repo.Id).OrderBy(p => p.Id).ToListAsync());

    [Fact]
    public async Task Question_that_is_still_being_written_is_waited_for()
    {
        var owner = await app.AddUserAsync("bekleyen");
        var path = app.PathOf(await app.AddRepoAsync(owner, "proje"));
        await using var gate = SecretGate.Open(app.Services.GetRequiredService<SecretScanner>(), "", path, [new string('a', 40)], NullLogger.Instance);
        var folder = gate.Environment.Values.Single();
        var objects = Directory.CreateDirectory(Path.Combine(path, "objects", "yeni")).FullName;

        // On Windows "mv" can still hold the file when it already has its name.
        await using (var question = new FileStream(Path.Combine(folder, "question"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await question.WriteAsync(System.Text.Encoding.UTF8.GetBytes(objects + "\n"));
            await question.FlushAsync();
            await Task.Delay(300);
        }

        var answer = Path.Combine(folder, "answer");
        await Eventually.GetAsync(() => Task.FromResult(File.Exists(answer)), exists => exists);
        Assert.StartsWith("yes", await File.ReadAllTextAsync(answer));
    }

    [Fact]
    public async Task Push_with_a_secret_is_refused_and_says_where_it_is()
    {
        var (repo, git, work) = await NewWorldAsync();
        var before = await git.DoAsync(work, "ls-remote", "origin");
        await git.CommitAsync(work, "ayar.env", $"AD=1\nTOKEN={Token}\n", "ayarlar");
        var commit = await git.DoAsync(work, "rev-parse", "--short=7", "HEAD");

        var push = await git.RunAsync(work, "push", "origin", "main", "main:dev");

        Assert.NotEqual(0, push.ExitCode);
        Assert.Contains($"ayar.env, satır 2 (commit {commit}): JustGitNet token'ı", push.Error);
        Assert.Contains($"git push -o {Bypass}", push.Error);
        Assert.DoesNotContain(Token, push.Error);
        Assert.Equal(before, await git.DoAsync(work, "ls-remote", "origin"));
        Assert.Single(await PushesAsync(repo));
        await app.AssertIntactAsync(repo);
    }

    [Fact]
    public async Task Secret_that_a_later_commit_removed_is_still_found()
    {
        var (_, git, work) = await NewWorldAsync();
        await git.CommitAsync(work, "a.txt", Token, "ekle");
        await git.CommitAsync(work, "a.txt", "temiz", "sil");

        Assert.NotEqual(0, (await git.RunAsync(work, "push", "origin", "main")).ExitCode);
        Assert.NotEqual(0, (await git.RunAsync(work, "push", "origin", "HEAD:refs/tags/v1")).ExitCode);

        await git.DoAsync(work, "reset", "--soft", "origin/main");
        await git.DoAsync(work, "commit", "--quiet", "-m", "temiz");
        await git.DoAsync(work, "push", "--quiet", "origin", "main");
    }

    [Fact]
    public async Task User_can_insist_and_the_list_of_pushes_says_so()
    {
        var (repo, git, work) = await NewWorldAsync();
        await git.CommitAsync(work, "test.txt", Token, "örnek anahtar");

        await git.DoAsync(work, "push", "--quiet", "-o", Bypass, "origin", "main");

        Assert.Equal([false, true], (await PushesAsync(repo)).Select(p => p.IsUnchecked));
        using var web = await WebClient.LoggedInAsync(app, repo.Owner.Username);
        Assert.Contains("şifre kontrolü atlandı", await web.GetTextAsync($"/{repo.Owner.Username}/proje/pushes"));

        // What is already there is not looked at again.
        await git.CommitAsync(work, "b.txt", "2", "devam");
        await git.DoAsync(work, "push", "--quiet", "origin", "main", "main:dev");
        await git.DoAsync(work, "push", "--quiet", "origin", ":dev");
    }

    [Fact]
    public async Task Secret_that_only_a_merge_brings_is_found()
    {
        var (_, git, work) = await NewWorldAsync();
        await git.DoAsync(work, "checkout", "--quiet", "-b", "yan");
        await git.CommitAsync(work, "b.txt", "b", "yan");
        await git.DoAsync(work, "checkout", "--quiet", "main");
        await git.CommitAsync(work, "c.txt", "c", "ana");
        await git.DoAsync(work, "merge", "--quiet", "--no-commit", "--no-ff", "yan");
        await File.WriteAllTextAsync(Path.Combine(work, "a.txt"), $"1\n{Token}\n");
        await git.DoAsync(work, "commit", "--quiet", "-am", "merge");

        var push = await git.RunAsync(work, "push", "origin", "main");

        Assert.NotEqual(0, push.ExitCode);
        Assert.Contains("a.txt, satır 2", push.Error);
    }

    [Fact]
    public async Task Other_things_a_push_can_hold_do_no_harm()
    {
        var (_, git, work) = await NewWorldAsync();

        // A tag on a file instead of a commit, a tag with a message, a binary file and a name with odd letters.
        await git.DoAsync(work, "tag", "dosya", "HEAD:a.txt");
        await git.DoAsync(work, "tag", "-a", "v1", "-m", "sürüm");
        await File.WriteAllBytesAsync(Path.Combine(work, "ş x.bin"), [0, 1, 2, 3]);
        await git.DoAsync(work, "add", ".");
        await git.DoAsync(work, "commit", "--quiet", "-m", "ikili");
        await git.DoAsync(work, "push", "--quiet", "origin", "main", "--tags");
    }

    [Fact]
    public async Task Check_that_takes_too_long_keeps_the_push_out_and_says_how_to_insist()
    {
        var (repo, git, work) = await NewWorldAsync();
        var scanner = new SecretScanner(app.Services.GetRequiredService<GitRunner>()) { TimeLimit = TimeSpan.Zero };
        var head = await git.DoAsync(work, "rev-parse", "HEAD");

        var result = await scanner.ScanAsync(app.PathOf(repo), Path.Combine(app.PathOf(repo), "objects"), [head]);

        Assert.True(result.IsCut);
        Assert.Contains("tamamlanamadı", SecretGate.Answer(result).Message);
        Assert.Contains($"git push -o {Bypass}", SecretGate.Answer(result).Message);
        Assert.False(SecretGate.Answer(result).IsAllowed);
    }

    private static async Task CommitBytesAsync(GitClient git, string work, string file, byte[] content)
    {
        await File.WriteAllBytesAsync(Path.Combine(work, file), content);
        await git.DoAsync(work, "add", ".");
        await git.DoAsync(work, "commit", "--quiet", "-m", file);
    }

    [Theory]
    [InlineData("utf-16", "AD=1\r\nTOKEN={0}\r\n", 2)]
    [InlineData("utf-16BE", "AD=1\r\nTOKEN={0}\r\n", 2)]
    [InlineData("iso-8859-1", "\0\u0001\0\u00ff\n\n\0{0}\0\u0002", 3)]
    public async Task Secret_in_a_file_that_git_does_not_show_is_found(string encoding, string text, int line)
    {
        var (repo, git, work) = await NewWorldAsync();
        var kind = System.Text.Encoding.GetEncoding(encoding);
        await CommitBytesAsync(git, work, "ş ayar.dat", [.. kind.GetPreamble(), .. kind.GetBytes(string.Format(text, Token))]);
        var commit = await git.DoAsync(work, "rev-parse", "--short=7", "HEAD");
        await CommitBytesAsync(git, work, "ş ayar.dat", [0, 1, 2]);

        var push = await git.RunAsync(work, "push", "origin", "main");

        Assert.NotEqual(0, push.ExitCode);
        Assert.Contains($"ş ayar.dat, satır {line} (commit {commit}): JustGitNet token'ı", push.Error);
        await app.AssertIntactAsync(repo);
    }

    [Fact]
    public async Task Secret_in_a_big_file_is_found()
    {
        var (_, git, work) = await NewWorldAsync();
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < 120_000; i++)
        {
            text.Append(i == 90_000 ? Token : new string('x', 99)).Append('\n');
        }

        await git.CommitAsync(work, "buyuk.sql", text.ToString(), "büyük");
        var push = await git.RunAsync(work, "push", "origin", "main");

        Assert.NotEqual(0, push.ExitCode);
        Assert.Contains("buyuk.sql, satır 90001", push.Error);
    }

    [Fact]
    public async Task Secret_that_only_a_merge_brings_in_a_binary_file_is_found()
    {
        var (_, git, work) = await NewWorldAsync();
        await CommitBytesAsync(git, work, "a.bin", [0, 1]);
        await git.DoAsync(work, "checkout", "--quiet", "-b", "yan");
        await CommitBytesAsync(git, work, "a.bin", [0, 2]);
        await git.DoAsync(work, "checkout", "--quiet", "main");
        await CommitBytesAsync(git, work, "a.bin", [0, 3]);
        Assert.NotEqual(0, (await git.RunAsync(work, "merge", "--quiet", "yan")).ExitCode);
        await CommitBytesAsync(git, work, "a.bin", [0, 4, 0, .. System.Text.Encoding.ASCII.GetBytes(Token), 0]);

        var push = await git.RunAsync(work, "push", "origin", "main");

        Assert.NotEqual(0, push.ExitCode);
        Assert.Contains("a.bin, satır 1", push.Error);
    }

    [Fact]
    public async Task Binary_file_that_had_the_secret_before_is_no_news()
    {
        var (_, git, work) = await NewWorldAsync();
        byte[] Content(byte start) => [0, start, 0, .. System.Text.Encoding.ASCII.GetBytes(Token), 0];
        await CommitBytesAsync(git, work, "a.bin", Content(1));
        await git.DoAsync(work, "push", "--quiet", "-o", Bypass, "origin", "main");

        await CommitBytesAsync(git, work, "a.bin", Content(2));
        await git.DoAsync(work, "push", "--quiet", "origin", "main");
        await git.DoAsync(work, "mv", "a.bin", "b.bin");
        await CommitBytesAsync(git, work, "c.bin", [0, 9]);
        await git.DoAsync(work, "push", "--quiet", "origin", "main");
    }
}
