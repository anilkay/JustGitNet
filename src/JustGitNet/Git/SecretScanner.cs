namespace JustGitNet.Git;

/// <summary>IsCut tells that there was no time for everything. What was found until then counts.</summary>
public sealed record SecretScanResult(IReadOnlyList<SecretFinding> Findings, bool IsCut);

/// <summary>Looks for secrets in the commits a push brings, before git takes them.</summary>
public sealed class SecretScanner(GitRunner git)
{
    /// <summary>For a single commit made on a page, which is not let in without a look: another attempt costs nothing.</summary>
    public const string NoTime = "Değişiklikte şifre olup olmadığına zamanında bakılamadı, bu yüzden kaydedilmedi. Yeniden deneyin.";

    /// <summary>The first push of a big project may take longer. It is let in then.</summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromSeconds(60);

    /// <param name="repoPath">The repository.</param>
    /// <param name="objectFolder">Where git keeps the new objects until the push is accepted.</param>
    /// <param name="ids">What the refs of the push shall point to.</param>
    /// <param name="ct">Ends the scan.</param>
    public async Task<SecretScanResult> ScanAsync(string repoPath, string objectFolder, IReadOnlyList<string> ids, CancellationToken ct = default)
    {
        var environment = new Dictionary<string, string>
        {
            ["GIT_OBJECT_DIRECTORY"] = objectFolder,
            ["GIT_ALTERNATE_OBJECT_DIRECTORIES"] = Path.GetFullPath(Path.Combine(repoPath, "objects")),
        };

        // A tag may name something else than a commit, which has no changes to look at.
        var asked = string.Concat(ids.Distinct().Select(id => $"{id}^{{commit}}\n"));
        var known = await git.RunAsync(
            ["--git-dir", repoPath, "cat-file", "--batch-check=%(objectname)"], ct, input: asked, environment: environment);
        if (known.ExitCode != 0)
        {
            throw new InvalidOperationException($"git cat-file failed: {known.Error.Trim()}");
        }

        var commits = known.Output.Split('\n').Where(line => line.Length is 40 or 64 && line.All(char.IsAsciiHexDigitLower)).ToList();
        if (commits.Count == 0)
        {
            return new SecretScanResult([], IsCut: false);
        }

        // Files over 10 MB count as binary: git would need several times their size in memory to compare them.
        using var process = git.Start(
            ["-c", "core.quotePath=false", "-c", "core.bigFileThreshold=10m", "--git-dir", repoPath,
                "log", "--stdin", "-p", "-U0", "--cc", "--no-color", "--no-ext-diff", "--no-textconv", "--format=commit %H", "--not", "--all"],
            environment: environment);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var scan = new SecretScan();
        try
        {
            limit.CancelAfter(TimeLimit);
            await process.StandardInput.WriteAsync(string.Concat(commits.Select(id => id + "\n")).AsMemory(), limit.Token);
            process.StandardInput.Close();
            await scan.ReadAsync(process.StandardOutput, limit.Token);
            if (scan.IsFull)
            {
                return new SecretScanResult(scan.Findings, IsCut: true);
            }

            await process.WaitForExitAsync(limit.Token);
            return process.ExitCode == 0
                ? new SecretScanResult(scan.Findings, IsCut: false)
                : throw new InvalidOperationException("git log failed.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new SecretScanResult(scan.Findings, IsCut: true);
        }
        finally
        {
            GitRunner.Kill(process);
        }
    }
}
