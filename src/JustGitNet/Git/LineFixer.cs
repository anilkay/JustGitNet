namespace JustGitNet.Git;

/// <summary>Changes a text file, or some lines of one, as a new commit. No branch is moved.</summary>
public sealed class LineFixer(GitRunner git, Merger merger, TreeEditor editor)
{
    private const string Mark = "\u00EF\u00BB\u00BF"; // The byte order mark that some editors put before the first line.

    /// <summary>
    /// The lines of a file as they are shown, or null if it is no text file or too long. The commit must be an id taken from
    /// git; the path may be any text.
    /// </summary>
    public async Task<IReadOnlyList<string>?> ReadAsync(string repoPath, string commit, string path, CancellationToken ct = default) =>
        await editor.FindAsync(repoPath, commit, path, ct) is { } file && await editor.ReadAsync(repoPath, file.Id, ct) is { } text
            ? [.. TreeEditor.Split(text).Select(line => TreeEditor.ToText(line).TrimEnd('\n').TrimEnd('\r'))]
            : null;

    /// <summary>
    /// Commits to a branch what these lines would have become in an earlier state of it, wherever they stand by now. Returns
    /// the id of the new commit; the tip itself if nothing would change; null if the lines are no longer the same.
    /// </summary>
    /// <param name="tip">Where the branch is.</param>
    /// <param name="seen">The commit in which the lines have the given numbers.</param>
    /// <param name="replacement">Whole lines, each with a line break at its end; or nothing.</param>
    /// <param name="objectFolder">Where the new objects go, if not into the repository.</param>
    public Task<string?> CommitAsync(
        string repoPath, string tip, string seen, string path, int firstLine, int lineCount, string replacement, string message, Person author, Person committer,
        CancellationToken ct = default, string? objectFolder = null) =>
        CommitAsync(repoPath, tip, seen, path, text => Replace(text, firstLine, lineCount, replacement), message, author, committer, objectFolder, ct);

    /// <summary>
    /// The whole text of a file for a form, with "\n" at the end of each line; null if a form would not bring it back as it is:
    /// it is no UTF-8 text, too long, or has characters that forms change on the way.
    /// </summary>
    public async Task<string?> ReadTextAsync(string repoPath, string commit, string path, CancellationToken ct = default)
    {
        if (await editor.FindAsync(repoPath, commit, path, ct) is not { } file || await editor.ReadAsync(repoPath, file.Id, ct) is not { } bytes)
        {
            return null;
        }

        var text = TreeEditor.ToText(WithoutMark(bytes)).ReplaceCrLf();
        return TreeEditor.FromText(text) == WithoutMark(bytes).ReplaceCrLf() && !text.Any(c => char.IsControl(c) && c is not ('\n' or '\t' or '\f')) ? text : null;
    }

    /// <summary>A text as a browser sends it, with "\n" for its line breaks. ReplaceLineEndings would touch more than those.</summary>
    public static string FromForm(string? text) => (text ?? "").ReplaceCrLf().Replace('\r', '\n');

    /// <summary>The same for the whole text of a file, which keeps its kind of line breaks. Lines that did not change stay as they are.</summary>
    public Task<string?> CommitTextAsync(
        string repoPath, string tip, string seen, string path, string text, string message, Person author, Person committer, CancellationToken ct = default,
        string? objectFolder = null) =>
        CommitAsync(repoPath, tip, seen, path, old => Rewrite(old, TreeEditor.FromText(FromForm(text))), message, author, committer, objectFolder, ct);

    private async Task<string?> CommitAsync(
        string repoPath, string tip, string seen, string path, Func<string, string?> change, string message, Person author, Person committer, string? objectFolder,
        CancellationToken ct)
    {
        if (await editor.FindAsync(repoPath, seen, path, ct) is not { } file || await editor.ReadAsync(repoPath, file.Id, ct) is not { } text || change(text) is not { } changed)
        {
            return null;
        }

        var tree = await editor.WriteTreeAsync(repoPath, seen, [(path, file.Mode, changed)], ct, objectFolder);
        if (seen != tip)
        {
            // Git knows best where the lines went in the meantime. It wants a commit for that, which nobody will see.
            var fix = await merger.CommitAsync(repoPath, tree, [seen], message, author, committer, ct, objectFolder);
            var merge = await git.RunAsync(["--git-dir", repoPath, "merge-tree", "--write-tree", "--no-messages", "--name-only", $"--merge-base={seen}", tip, fix], ct, objectFolder: objectFolder);
            if (merge.ExitCode == 1)
            {
                return null;
            }

            tree = TreeEditor.Expect(merge, "merge-tree");
        }

        var before = TreeEditor.Expect(await git.RunAsync(["--git-dir", repoPath, "rev-parse", "--verify", $"{tip}^{{tree}}"], ct), "rev-parse");
        return tree == before ? tip : await merger.CommitAsync(repoPath, tree, [tip], message, author, committer, ct, objectFolder);
    }

    private static string WithoutMark(string bytes) => bytes.StartsWith(Mark, StringComparison.Ordinal) ? bytes[Mark.Length..] : bytes;

    /// <summary>What a file becomes when a form brings this text for it.</summary>
    private static string Rewrite(string old, string text)
    {
        var (before, after) = (TreeEditor.Split(WithoutMark(old)), TreeEditor.Split(text));
        var plain = before.ConvertAll(line => line.ReplaceCrLf());
        var top = 0;
        while (top < Math.Min(plain.Count, after.Count) && plain[top] == after[top])
        {
            top++;
        }

        var bottom = 0;
        while (bottom < Math.Min(plain.Count, after.Count) - top && plain[^(bottom + 1)] == after[^(bottom + 1)])
        {
            bottom++;
        }

        // Most files have one kind of line break. In one with both, new lines are like the first.
        var hasCr = before.Count > 0 && before[0].EndsWith("\r\n", StringComparison.Ordinal);
        var middle = after.Skip(top).SkipLast(bottom).Select(line => hasCr ? line.Replace("\n", "\r\n", StringComparison.Ordinal) : line);
        return string.Concat([old[..^WithoutMark(old).Length], .. before.Take(top), .. middle, .. before.TakeLast(bottom)]);
    }

    /// <summary>Null if the text does not have these lines.</summary>
    private static string? Replace(string text, int firstLine, int lineCount, string replacement)
    {
        var lines = TreeEditor.Split(text);
        if (firstLine < 1 || lineCount < 1 || firstLine - 1 > lines.Count - lineCount)
        {
            return null;
        }

        var (first, last) = (lines[firstLine - 1], lines[firstLine + lineCount - 2]);
        var put = TreeEditor.FromText(replacement);
        if (first.EndsWith("\r\n", StringComparison.Ordinal))
        {
            put = put.Replace("\n", "\r\n", StringComparison.Ordinal);
        }

        if (!last.EndsWith('\n'))
        {
            put = put.TrimEnd('\n').TrimEnd('\r');
        }

        if (firstLine == 1 && first.StartsWith(Mark, StringComparison.Ordinal) && !put.StartsWith(Mark, StringComparison.Ordinal))
        {
            put = Mark + put;
        }

        return string.Concat([.. lines.Take(firstLine - 1), put, .. lines.Skip(firstLine - 1 + lineCount)]);
    }
}

file static class LineBreaks
{
    public static string ReplaceCrLf(this string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}
