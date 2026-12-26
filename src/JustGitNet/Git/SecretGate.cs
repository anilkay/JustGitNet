using System.Text;

namespace JustGitNet.Git;

/// <summary>
/// Stands between a push that has arrived and its acceptance. git runs a "pre-receive" hook at that moment, while the new
/// objects are still in a folder of their own, and deletes them if the hook says no. The hook is a few lines of shell that put
/// a question into a folder and wait for the answer; everything else happens here.
/// </summary>
public sealed class SecretGate : IAsyncDisposable
{
    public const string FolderPrefix = "justgitnet-push-";

    /// <summary>What a user gives to "git push -o" when it is no secret after all.</summary>
    public const string Bypass = "sifre-degil";

    private const string FolderVariable = "JUSTGITNET_GATE";
    private const string HookName = "pre-receive";
    private const int MaxReads = 250;
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(20);

    private const string Hook = """
        #!/bin/sh
        # Written by JustGitNet at every start. It asks the server whether this push may be accepted, and waits for the answer.
        gate=$JUSTGITNET_GATE
        printf '%s\n' "$GIT_QUARANTINE_PATH" > "$gate/question.tmp" && mv "$gate/question.tmp" "$gate/question" || exit 1
        turns=0
        while [ ! -f "$gate/answer" ]; do
            turns=$((turns + 1))
            [ -d "$gate" ] && [ "$turns" -lt 12000 ] || exit 1
            sleep 0.05
        done
        {
            read -r verdict
            while IFS= read -r line; do printf '%s\n' "$line"; done
        } < "$gate/answer" >&2
        [ "$verdict" = yes ]

        """;

    private readonly CancellationTokenSource _stop = new();
    private readonly string _folder;
    private readonly string _hooks;
    private readonly ILogger _logger;
    private readonly Task _serving;

    private SecretGate(SecretScanner scanner, string hooks, string repoPath, IReadOnlyList<string> ids, ILogger logger)
    {
        (_hooks, _logger) = (hooks, logger);
        _folder = Directory.CreateTempSubdirectory(FolderPrefix).FullName;
        _serving = ServeAsync(scanner, repoPath, ids);
    }

    /// <summary>Whether git has asked. If it did not and the push has landed, nobody has looked at it.</summary>
    public bool WasAsked { get; private set; }

    public IReadOnlyList<string> Arguments => ["-c", $"core.hooksPath={_hooks}"];

    public IReadOnlyDictionary<string, string> Environment => new Dictionary<string, string> { [FolderVariable] = _folder.Replace('\\', '/') };

    public static SecretGate Open(SecretScanner scanner, string hooks, string repoPath, IReadOnlyList<string> ids, ILogger logger) =>
        new(scanner, hooks, repoPath, ids, logger);

    /// <summary>Writes the hook, which needs a place where programs may run.</summary>
    public static async Task InstallAsync(string hooks)
    {
        Directory.CreateDirectory(hooks);
        var file = Path.Combine(hooks, HookName);

        // Another process of the application, such as an admin command, may be starting while git runs the old one.
        var text = Hook.ReplaceLineEndings("\n");
        if (!File.Exists(file) || await File.ReadAllTextAsync(file) != text)
        {
            var next = $"{file}.{Guid.NewGuid():N}";
            await File.WriteAllTextAsync(next, text);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(next, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            File.Move(next, file, overwrite: true);
        }
    }

    /// <summary>
    /// Whether git runs the hook there. It leaves out one that it may not run, such as on a disk where no programs may, and then lets every push in.
    /// </summary>
    public static async Task<bool> IsWorkingAsync(GitRunner git, string hooks, ILogger logger)
    {
        var folder = Directory.CreateTempSubdirectory(FolderPrefix).FullName;
        try
        {
            var repo = Path.Combine(folder, "repo.git");
            var made = await git.RunAsync(["init", "--quiet", "--bare", "--template=", repo]);
            await File.WriteAllTextAsync(Path.Combine(folder, "answer"), "yes\n");
            var run = await git.RunAsync(
                ["--git-dir", repo, "-c", $"core.hooksPath={hooks}", "hook", "run", HookName],
                environment: new Dictionary<string, string> { [FolderVariable] = folder.Replace('\\', '/') });
            var isWorking = made.ExitCode == 0 && run.ExitCode == 0 && File.Exists(Path.Combine(folder, "question"));
            if (!isWorking)
            {
                logger.LogError("git could not run the hook in {Folder}: {Error}", hooks, (made.Error + run.Error).Trim());
            }

            return isWorking;
        }
        finally
        {
            await GitFolder.DeleteAsync(folder, logger);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _serving.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _stop.Dispose();
        await GitFolder.DeleteAsync(_folder, _logger);
    }

    private async Task ServeAsync(SecretScanner scanner, string repoPath, IReadOnlyList<string> ids)
    {
        var question = Path.Combine(_folder, "question");
        while (!File.Exists(question))
        {
            await Task.Delay(Pause, _stop.Token);
        }

        WasAsked = true;
        var (isAllowed, message) = (false, $"Push'ta şifre olup olmadığı kontrol edilemedi. Yine de göndermek için: git push -o {Bypass}");
        try
        {
            var objects = Path.GetFullPath((await ReadAsync(question)).TrimEnd('\r', '\n'));
            var home = Path.GetFullPath(Path.Combine(repoPath, "objects")) + Path.DirectorySeparatorChar;
            if (!objects.StartsWith(home, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"git keeps the new objects in an unexpected place: {objects}");
            }

            (isAllowed, message) = Answer(await scanner.ScanAsync(repoPath, objects, ids, _stop.Token));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogError(error, "A push could not be checked for secrets");
        }

        // A name of its own first, so that the hook never reads half an answer.
        var answer = Path.Combine(_folder, "answer");
        await File.WriteAllTextAsync(answer + ".tmp", $"{(isAllowed ? "yes" : "no")}\n{(message.Length > 0 ? $"JustGitNet: {message}\n" : "")}", _stop.Token);
        File.Move(answer + ".tmp", answer);
    }

    /// <summary>On Windows the program that gave the file its name can still hold it for a moment.</summary>
    private async Task<string> ReadAsync(string question)
    {
        for (var turn = 1; ; turn++)
        {
            try
            {
                return await File.ReadAllTextAsync(question, _stop.Token);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException && turn < MaxReads)
            {
                await Task.Delay(Pause, _stop.Token);
            }
        }
    }

    /// <summary>What the user reads. The secret itself is not repeated: terminals and CI logs are kept.</summary>
    public static (bool IsAllowed, string Message) Answer(SecretScanResult result)
    {
        if (result.Findings.Count == 0)
        {
            return result.IsCut
                ? (false, $"Push reddedildi: çok büyük olduğu için şifre kontrolü zamanında tamamlanamadı.\n  Commit'leri birkaç push'a bölün. İçlerinde şifre olmadığından eminseniz:  git push -o {Bypass}")
                : (true, "");
        }

        var text = new StringBuilder("Push reddedildi: içinde şifre ya da anahtar var.\n");
        foreach (var finding in result.Findings)
        {
            var path = string.Concat(finding.Path.Select(letter => char.IsControl(letter) ? '?' : letter));
            text.Append($"  {path}, satır {finding.Line} (commit {finding.Commit[..7]}): {finding.Kind}\n");
        }

        if (result.IsCut)
        {
            text.Append("  ... başkaları da olabilir\n");
        }

        return (false, text.Append($"""

              Yeni bir commit ile silmek yetmez, eski commit'te kalır. O commit'i düzeltip yeniden push'layın:
                son commit ise:   git commit --amend
                daha eskiyse:     git rebase -i <commit>^
              Gerçek bir anahtar değilse:  git push -o {Bypass}
            """.ReplaceLineEndings("\n")).ToString());
    }
}
