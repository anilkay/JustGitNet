using System.Diagnostics;
using System.Security.Cryptography;
using JustGitNet.Data;
using JustGitNet.Git;

namespace JustGitNet.Tests;

/// <summary>These measure memory and look for processes, so nothing else may run at the same time.</summary>
[CollectionDefinition(nameof(LargeGitTests), DisableParallelization = true)]
public class LargeGitCollection;

/// <summary>One commit with a 100 MB file that does not compress, ready to push.</summary>
public sealed class LargeCommit : AppFixture
{
    public GitClient Git { get; private set; } = null!;

    public User Owner { get; private set; } = null!;

    public string Work { get; private set; } = null!;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        Owner = await AddUserAsync("sahip");
        Git = new GitClient(BaseAddress, "sahip", TokenOf("sahip"));
        Work = Git.NewFolder();
        await Git.DoAsync(Work, "init", "--quiet");
        await using (var file = File.Create(Path.Combine(Work, "buyuk.bin")))
        {
            for (var i = 0; i < 100; i++)
            {
                await file.WriteAsync(RandomNumberGenerator.GetBytes(1024 * 1024));
            }
        }

        await Git.DoAsync(Work, "add", ".");
        await Git.DoAsync(Work, "commit", "--quiet", "-m", "büyük");
    }

    public override async Task DisposeAsync()
    {
        Git.Dispose();
        await base.DisposeAsync();
    }
}

[Collection(nameof(LargeGitTests))]
public class LargeGitTests(LargeCommit app) : IClassFixture<LargeCommit>
{
    [Fact]
    public async Task Large_push_is_streamed()
    {
        await app.AddRepoAsync(app.Owner, "akan");
        GC.Collect();
        var before = GC.GetTotalMemory(forceFullCollection: true);
        long highest = 0;

        var push = app.Git.RunAsync(app.Work, "push", app.Git.UrlOf("sahip", "akan"), "main");
        while (!push.IsCompleted)
        {
            highest = Math.Max(highest, GC.GetTotalMemory(forceFullCollection: false));
            await Task.Delay(5);
        }

        Assert.True((await push).ExitCode == 0, (await push).Error);
        Assert.InRange(highest - before, long.MinValue, 50 * 1024 * 1024);
    }

    [Fact]
    public async Task Cut_off_push_leaves_nothing_behind()
    {
        var repo = await app.AddRepoAsync(app.Owner, "kesik");
        var path = app.PathOf(repo);
        using var push = app.Git.Start(app.Work, "push", app.Git.UrlOf("sahip", "kesik"), "main");
        await WaitUntilAsync(() => Directory.GetDirectories(Path.Combine(path, "objects"), "tmp_objdir-*").Length > 0);

        var running = RunningGit();
        GitRunner.Kill(push);

        await WaitUntilAsync(() => !RunningGit().Overlaps(running));
        Assert.False(File.Exists(Path.Combine(path, "refs", "heads", "main")));
        await app.AssertIntactAsync(repo);
        await app.Git.DoAsync(app.Work, "push", "--quiet", app.Git.UrlOf("sahip", "kesik"), "main");
        await app.AssertIntactAsync(repo);
    }

    [Fact]
    public async Task Cut_off_clone_stops_the_server_side()
    {
        await app.AddRepoAsync(app.Owner, "okunan");
        await app.Git.DoAsync(app.Work, "push", "--quiet", app.Git.UrlOf("sahip", "okunan"), "main");
        var target = app.Git.NewFolder();
        using var clone = app.Git.Start(target, "clone", app.Git.UrlOf("sahip", "okunan"), ".");
        var packs = Path.Combine(target, ".git", "objects", "pack");
        await WaitUntilAsync(() => Directory.Exists(packs) && Directory.GetFiles(packs, "tmp_pack_*").Length > 0);

        var running = RunningGit();
        GitRunner.Kill(clone);

        await WaitUntilAsync(() => !RunningGit().Overlaps(running));
    }

    private static HashSet<int> RunningGit()
    {
        var ids = new HashSet<int>();
        foreach (var process in Process.GetProcessesByName("git"))
        {
            using (process)
            {
                ids.Add(process.Id);
            }
        }

        return ids;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "Timed out.");
            await Task.Delay(5);
        }
    }
}

public sealed class ImpatientApp : AppFixture
{
    public ImpatientApp() => With("JustGitNet:IdleTimeout", "00:00:02");
}

public class GitHttpIdleTests(ImpatientApp app) : IClassFixture<ImpatientApp>
{
    /// <summary>A laptop that goes to sleep closes nothing; the server just stops hearing from it.</summary>
    [Theory]
    [InlineData("git-receive-pack", "0073{0} {1} refs/heads/main\0report-status0000PACK")]
    [InlineData("git-receive-pack", "00")]
    [InlineData("git-upload-pack", "0032want ")]
    public async Task Silent_connection_is_ended(string service, string start)
    {
        var name = "u" + Guid.NewGuid().ToString("N")[..8];
        var repo = await app.AddRepoAsync(await app.AddUserAsync(name), "proje");
        var body = string.Format(System.Globalization.CultureInfo.InvariantCulture, start, new string('0', 40), new string('a', 40));
        var credentials = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{name}:{app.TokenOf(name)}"));
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync("127.0.0.1", app.BaseAddress.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(
            $"POST /{name}/proje.git/{service} HTTP/1.1\r\nHost: localhost\r\nAuthorization: Basic {credentials}\r\nContent-Length: 100000\r\n\r\n{body}"));

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var answer = await new StreamReader(stream).ReadLineAsync(limit.Token);

        Assert.Contains("408", answer);
        await app.AssertIntactAsync(repo);
    }
}

public sealed class SmallLimitApp : AppFixture
{
    public SmallLimitApp() => With("JustGitNet:MaxPushBytes", "1048576");
}

public class GitHttpLimitTests(SmallLimitApp app) : IClassFixture<SmallLimitApp>
{
    [Fact]
    public async Task Push_over_the_limit_changes_nothing()
    {
        var owner = await app.AddUserAsync("sinir");
        var repo = await app.AddRepoAsync(owner, "proje");
        using var git = new GitClient(app.BaseAddress, "sinir", app.TokenOf("sinir"));
        var work = await git.CloneAsync("sinir", "proje");
        await git.CommitAsync(work, "kucuk.txt", "a", "küçük");
        await git.DoAsync(work, "push", "--quiet", "origin", "main:kucuk");
        await File.WriteAllBytesAsync(Path.Combine(work, "buyuk.bin"), RandomNumberGenerator.GetBytes(5 * 1024 * 1024));
        await git.DoAsync(work, "add", ".");
        await git.DoAsync(work, "commit", "--quiet", "-m", "büyük");

        var push = await git.RunAsync(work, "push", "origin", "main");

        Assert.NotEqual(0, push.ExitCode);
        Assert.Contains("413", push.Error);
        Assert.DoesNotContain("refs/heads/main", await git.DoAsync(work, "ls-remote", "origin"));
        await app.AssertIntactAsync(repo);
    }
}
