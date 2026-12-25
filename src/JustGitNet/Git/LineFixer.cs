using System.Text;

namespace JustGitNet.Git;

/// <summary>Puts other lines in the place of some lines of a file, as a new commit. No branch is moved.</summary>
public sealed class LineFixer(GitRunner git, Merger merger)
{
    private const int MaxLength = 1024 * 1024;

    // One character for each byte, so that whatever encoding a file has comes out as it went in.
    private static readonly Encoding Bytes = Encoding.Latin1;

    /// <summary>
    /// The lines of a file as they are shown, or null if it is no text file or too long. The commit must be an id taken from
    /// git; the path may be any text.
    /// </summary>
    public async Task<IReadOnlyList<string>?> ReadAsync(string repoPath, string commit, string path, CancellationToken ct = default) =>
        await FindAsync(repoPath, commit, path, ct) is { } file && await ReadAsync(repoPath, file.Id, ct) is { } text
            ? [.. Split(text).Select(line => Encoding.UTF8.GetString(Bytes.GetBytes(line)).TrimEnd('\n').TrimEnd('\r'))]
            : null;

    /// <summary>
    /// Commits to a branch what these lines would have become in an earlier state of it, wherever they stand by now. Returns
    /// the id of the new commit; the tip itself if nothing would change; null if the lines are no longer the same.
    /// </summary>
    /// <param name="tip">Where the branch is.</param>
    /// <param name="seen">The commit in which the lines have the given numbers.</param>
    /// <param name="replacement">Whole lines, each with a line break at its end; or nothing.</param>
    public async Task<string?> CommitAsync(
        string repoPath, string tip, string seen, string path, int firstLine, int lineCount, string replacement, string message, Person author, Person committer,
        CancellationToken ct = default)
    {
        if (await FindAsync(repoPath, seen, path, ct) is not { } file || await ReadAsync(repoPath, file.Id, ct) is not { } text
            || Replace(text, firstLine, lineCount, replacement) is not { } changed)
        {
            return null;
        }

        var tree = await WriteTreeAsync(repoPath, seen, path, file.Mode, await WriteAsync(repoPath, changed, ct), ct);
        if (seen != tip)
        {
            // Git knows best where the lines went in the meantime. It wants a commit for that, which nobody will see.
            var fix = await merger.CommitAsync(repoPath, tree, [seen], message, author, committer, ct);
            var merge = await git.RunAsync(["--git-dir", repoPath, "merge-tree", "--write-tree", "--no-messages", "--name-only", $"--merge-base={seen}", tip, fix], ct);
            if (merge.ExitCode == 1)
            {
                return null;
            }

            tree = Expect(merge, "merge-tree");
        }

        var before = Expect(await git.RunAsync(["--git-dir", repoPath, "rev-parse", "--verify", $"{tip}^{{tree}}"], ct), "rev-parse");
        return tree == before ? tip : await merger.CommitAsync(repoPath, tree, [tip], message, author, committer, ct);
    }

    /// <summary>Null if the text does not have these lines.</summary>
    private static string? Replace(string text, int firstLine, int lineCount, string replacement)
    {
        const string mark = "\u00EF\u00BB\u00BF"; // The byte order mark that some editors put before the first line.
        var lines = Split(text);
        if (firstLine < 1 || lineCount < 1 || firstLine - 1 > lines.Count - lineCount)
        {
            return null;
        }

        var (first, last) = (lines[firstLine - 1], lines[firstLine + lineCount - 2]);
        var put = Bytes.GetString(Encoding.UTF8.GetBytes(replacement));
        if (first.EndsWith("\r\n", StringComparison.Ordinal))
        {
            put = put.Replace("\n", "\r\n", StringComparison.Ordinal);
        }

        if (!last.EndsWith('\n'))
        {
            put = put.TrimEnd('\n').TrimEnd('\r');
        }

        if (firstLine == 1 && first.StartsWith(mark, StringComparison.Ordinal) && !put.StartsWith(mark, StringComparison.Ordinal))
        {
            put = mark + put;
        }

        return string.Concat([.. lines.Take(firstLine - 1), put, .. lines.Skip(firstLine - 1 + lineCount)]);
    }

    /// <summary>Each with its line break.</summary>
    private static List<string> Split(string text)
    {
        var lines = new List<string>();
        for (var start = 0; start < text.Length;)
        {
            var end = text.IndexOf('\n', start) is var found and >= 0 ? found + 1 : text.Length;
            lines.Add(text[start..end]);
            start = end;
        }

        return lines;
    }

    private async Task<(string Mode, string Id)?> FindAsync(string repoPath, string commit, string path, CancellationToken ct)
    {
        var result = await git.RunAsync(["--git-dir", repoPath, "--literal-pathspecs", "ls-tree", "-z", commit, "--", path], ct);
        return result.ExitCode == 0 && result.Output.TrimEnd('\0').Split('\t', 2) is [var about, var name] && name == path
            && about.Split(' ') is [("100644" or "100755") and var mode, "blob", var id]
                ? (mode, id)
                : null;
    }

    private async Task<string?> ReadAsync(string repoPath, string id, CancellationToken ct)
    {
        using var process = git.Start(["--git-dir", repoPath, "cat-file", "blob", id]);
        try
        {
            process.StandardInput.Close();
            var content = new MemoryStream();
            var buffer = new byte[64 * 1024];
            int count;
            while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer, ct)) > 0)
            {
                content.Write(buffer, 0, count);
                if (content.Length > MaxLength)
                {
                    return null;
                }
            }

            await process.WaitForExitAsync(ct);
            var text = Bytes.GetString(content.GetBuffer(), 0, (int)content.Length);
            return process.ExitCode != 0 ? throw new InvalidOperationException("git cat-file failed.") : text.Contains('\0') ? null : text;
        }
        finally
        {
            GitRunner.Kill(process);
        }
    }

    private async Task<string> WriteAsync(string repoPath, string text, CancellationToken ct)
    {
        using var process = git.Start(["--git-dir", repoPath, "hash-object", "-w", "--stdin"]);
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(Bytes.GetBytes(text), ct);
            process.StandardInput.Close();
            var id = (await process.StandardOutput.ReadToEndAsync(ct)).Trim();
            await process.WaitForExitAsync(ct);
            return process.ExitCode == 0 ? id : throw new InvalidOperationException("git hash-object failed.");
        }
        finally
        {
            GitRunner.Kill(process);
        }
    }

    /// <summary>The files of a commit with another content for one of them.</summary>
    private async Task<string> WriteTreeAsync(string repoPath, string commit, string path, string mode, string blob, CancellationToken ct)
    {
        var folder = Directory.CreateTempSubdirectory("justgitnet-fix-").FullName;
        try
        {
            var index = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = Path.Combine(folder, "index") };
            Expect(await git.RunAsync(["--git-dir", repoPath, "read-tree", commit], ct, environment: index), "read-tree");
            Expect(await git.RunAsync(["--git-dir", repoPath, "update-index", "-z", "--index-info"], ct, input: $"{mode} {blob}\t{path}\0", environment: index), "update-index");
            return Expect(await git.RunAsync(["--git-dir", repoPath, "write-tree"], ct, environment: index), "write-tree");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string Expect(GitResult result, string command) =>
        result.ExitCode == 0 ? result.Output.Trim() : throw new InvalidOperationException($"git {command} failed: {result.Error.Trim()}");
}
