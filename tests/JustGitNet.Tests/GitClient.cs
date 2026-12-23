using System.Diagnostics;
using System.Text;
using JustGitNet.Git;

namespace JustGitNet.Tests;

/// <summary>
/// The real git command line, as a user would run it, in a temporary folder of its own. It sees
/// neither the machine's git configuration nor its stored credentials.
/// </summary>
public sealed class GitClient : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "justgitnet-tests", "client-" + Guid.NewGuid().ToString("N"));
    private readonly Uri _server;
    private int _clones;

    public GitClient(Uri baseAddress, string user, string password = "parola-12345")
    {
        _server = new UriBuilder(baseAddress)
        {
            UserName = Uri.EscapeDataString(user),
            Password = Uri.EscapeDataString(password),
        }.Uri;
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "gitconfig"), $"""
            [user]
                name = {user}
                email = {user}@example.com
            [init]
                defaultBranch = main
            [core]
                compression = 0
            [advice]
                detachedHead = false
            """);
    }

    public Dictionary<string, string> Environment { get; } = [];

    public string UrlOf(string owner, string repo) => $"{_server.AbsoluteUri}{owner}/{repo}.git";

    public string NewFolder()
    {
        var path = Path.Combine(_root, "work" + Interlocked.Increment(ref _clones));
        Directory.CreateDirectory(path);
        return path;
    }

    public Process Start(string workDir, params string[] args)
    {
        var start = new ProcessStartInfo("git", args)
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_root, "gitconfig");
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        foreach (var (key, value) in Environment)
        {
            start.Environment[key] = value;
        }

        return Process.Start(start)!;
    }

    public Task<GitResult> RunAsync(string workDir, params string[] args) => RunWithInputAsync(workDir, "", args);

    public async Task<GitResult> RunWithInputAsync(string workDir, string input, params string[] args)
    {
        using var process = Start(workDir, args);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(input);
        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            GitRunner.Kill(process);
            Assert.Fail($"git {string.Join(' ', args)} did not finish.");
        }

        return new GitResult(process.ExitCode, await output, await error);
    }

    /// <summary>Runs git and expects it to succeed.</summary>
    public async Task<string> DoAsync(string workDir, params string[] args)
    {
        var result = await RunAsync(workDir, args);
        Assert.True(result.ExitCode == 0, $"git {string.Join(' ', args)}: {result.Error}");
        return result.Output.Trim();
    }

    public async Task<string> CloneAsync(string owner, string repo)
    {
        var folder = NewFolder();
        await DoAsync(folder, "clone", "--quiet", UrlOf(owner, repo), ".");
        return folder;
    }

    public async Task CommitAsync(string workDir, string file, string content, string message)
    {
        await File.WriteAllTextAsync(Path.Combine(workDir, file), content);
        await DoAsync(workDir, "add", "--", file);
        await DoAsync(workDir, "commit", "--quiet", "-m", message);
    }

    public void Dispose() => TestFiles.DeleteFolder(_root);
}
