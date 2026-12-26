using System.Text;

namespace JustGitNet.Git;

/// <summary>IsCut tells that there was no time for everything. What was found until then counts.</summary>
public sealed record SecretScanResult(IReadOnlyList<SecretFinding> Findings, bool IsCut);

/// <summary>Looks for secrets in the commits a push brings, before git takes them.</summary>
public sealed class SecretScanner(GitRunner git)
{
    /// <summary>For a single commit made on a page, which is not let in without a look: another attempt costs nothing.</summary>
    public const string NoTime = "Değişiklikte şifre olup olmadığına zamanında bakılamadı, bu yüzden kaydedilmedi. Yeniden deneyin.";

    /// <summary>What takes longer is not let in, unless a person insists. The hook waits for the answer twice as long.</summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromMinutes(5);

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

        // Files over 10 MB count as binary: git would need several times their size in memory to compare them. Binary files follow below.
        using var process = git.Start(
            ["-c", "core.quotePath=false", "-c", "core.bigFileThreshold=10m", "--git-dir", repoPath,
                "log", "--stdin", "-p", "-U0", "--cc", "--no-color", "--no-ext-diff", "--no-textconv", "--format=commit %H", "--not", "--all"],
            environment: environment);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var scan = new SecretScan();
        var findings = new List<SecretFinding>();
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
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException("git log failed.");
            }

            if (scan.Hidden.Count > 0)
            {
                await ScanHiddenAsync(repoPath, objectFolder, scan.Hidden, environment, findings, limit.Token);
            }

            var all = scan.Findings.Concat(findings).Distinct().ToList();
            return new SecretScanResult([.. all.Take(SecretScan.MaxFindings)], IsCut: all.Count >= SecretScan.MaxFindings);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new SecretScanResult([.. scan.Findings.Concat(findings).Distinct().Take(SecretScan.MaxFindings)], IsCut: true);
        }
        finally
        {
            GitRunner.Kill(process);
        }
    }

    /// <summary>
    /// Looks into the files whose changes git does not print. They are read as a whole, so a secret that the file had before counts as no news.
    /// </summary>
    private async Task ScanHiddenAsync(
        string repoPath, string objectFolder, IReadOnlyCollection<string> commits, IReadOnlyDictionary<string, string> environment, List<SecretFinding> findings, CancellationToken ct)
    {
        using var changes = git.Start(["--git-dir", repoPath, "diff-tree", "--stdin", "--root", "-r", "-c", "-M", "--raw", "-z", "--no-abbrev"], environment: environment);

        // What the repository has already is not found here, such as a file that was only moved.
        using var news = BlobReader.Start(git, repoPath, new Dictionary<string, string> { ["GIT_OBJECT_DIRECTORY"] = objectFolder });
        BlobReader? before = null;
        try
        {
            var asking = AskAsync();
            var seen = new HashSet<string>();
            var fields = ReadFieldsAsync(changes.StandardOutput, ct).GetAsyncEnumerator(ct);
            await using var _ = fields.ConfigureAwait(false);
            var commit = "";
            while (findings.Count < SecretScan.MaxFindings && await fields.MoveNextAsync())
            {
                if (!fields.Current.StartsWith(':'))
                {
                    commit = fields.Current;
                    continue;
                }

                // ":<mode> <mode> <id> <id> <status>". A merge has one more colon, mode and id for each further parent.
                var parents = fields.Current.LastIndexOf(':') + 1;
                var parts = fields.Current[parents..].Split(' ');
                var (mode, ids, status) = (parts[parents], parts[(parents + 1)..^1], parts[^1]);
                await fields.MoveNextAsync();
                if (parents == 1 && status[0] is 'R' or 'C')
                {
                    // The old name came first.
                    await fields.MoveNextAsync();
                }

                var path = fields.Current;
                const string submodule = "160000";
                if (mode == submodule || !seen.Add(ids[^1]) || await news.OpenAsync(ids[^1], ct) is not { } content)
                {
                    continue;
                }

                var scan = new SecretScan(commit, path);
                await scan.ReadAsync(content, ct);
                if (scan.Findings.Count == 0)
                {
                    continue;
                }

                before ??= BlobReader.Start(git, repoPath, environment);
                var known = new HashSet<string>();
                foreach (var id in ids[..^1])
                {
                    if (await before.OpenAsync(id, ct) is { } old)
                    {
                        known.UnionWith(await ReadAllAsync(old));
                    }
                }

                if (known.Count > 0)
                {
                    scan = new SecretScan(commit, path, known);
                    await scan.ReadAsync((await news.OpenAsync(ids[^1], ct))!, ct);
                }

                findings.AddRange(scan.Findings);
            }

            if (findings.Count < SecretScan.MaxFindings)
            {
                await asking;
                await changes.WaitForExitAsync(ct);
                if (changes.ExitCode != 0)
                {
                    throw new InvalidOperationException("git diff-tree failed.");
                }
            }
        }
        finally
        {
            before?.Dispose();
            GitRunner.Kill(changes);
        }

        // Written while the answers are read: git gives the first before it has read the last.
        async Task AskAsync()
        {
            try
            {
                foreach (var commit in commits)
                {
                    await changes.StandardInput.WriteAsync($"{commit}\n".AsMemory(), ct);
                }

                changes.StandardInput.Close();
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // git has ended, and its exit code says why; or nobody waits for it any more.
            }
        }

        async Task<IReadOnlySet<string>> ReadAllAsync(TextReader old)
        {
            var all = new SecretScan("", "") { MayStop = false };
            await all.ReadAsync(old, ct);
            return all.Texts;
        }
    }

    private static async IAsyncEnumerable<string> ReadFieldsAsync(StreamReader from, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var field = new StringBuilder();
        var buffer = new char[8 * 1024];
        while (await from.ReadAsync(buffer.AsMemory(), ct) is > 0 and var length)
        {
            var start = 0;
            while (Array.IndexOf(buffer, '\0', start, length - start) is >= 0 and var end)
            {
                yield return field.Append(buffer, start, end - start).ToString();
                field.Clear();
                start = end + 1;
            }

            field.Append(buffer, start, length - start);
        }
    }
}
