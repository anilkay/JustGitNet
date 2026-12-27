namespace JustGitNet.Git;

/// <summary>A place that both sides of a merge have changed, with whole lines of either. One character stands for each byte.</summary>
public sealed record ConflictSides(string Target, string Source)
{
    /// <summary>First those of the target, then those of the source.</summary>
    public string Both => Target + Source;
}

/// <summary>A file with conflicts. What git could merge stands around them: Plain has one part more than there are conflicts.</summary>
public sealed record ConflictFile(string Path, string Mode, IReadOnlyList<string> Plain, IReadOnlyList<ConflictSides> Conflicts);

/// <summary>Finds the conflicts of a merge, and merges with an answer to each. No branch is moved.</summary>
public sealed class ConflictSolver(GitRunner git, TreeEditor editor, ILogger<ConflictSolver> logger)
{
    /// <summary>More than that is no work for a page.</summary>
    public const int MaxFiles = 20;

    public const int MaxConflicts = 100;

    /// <summary>
    /// Null if there is no conflict, or one that is not about lines of text: a deleted file, a picture and the like. Both must be ids taken from git.
    /// </summary>
    public async Task<IReadOnlyList<ConflictFile>?> FindAsync(string repoPath, string target, string source, CancellationToken ct = default)
    {
        await using var objects = await TemporaryObjects.CreateAsync(repoPath, logger, ct);
        return (await MergeAsync(repoPath, target, source, objects.Folder, ct))?.Files;
    }

    /// <summary>The tree of the merge with the answers in the place of the conflicts, in their order through all files; null if they do not fit.</summary>
    /// <param name="answers">Whole lines, one character for each byte, for each conflict.</param>
    public async Task<string?> SolveAsync(string repoPath, string target, string source, IReadOnlyList<string> answers, CancellationToken ct = default, string? objectFolder = null)
    {
        if (await MergeAsync(repoPath, target, source, objectFolder, ct) is not var (tree, files) || files.Sum(f => f.Conflicts.Count) != answers.Count)
        {
            return null;
        }

        var next = 0;
        var solved = new List<(string Path, string Mode, string Bytes)>();
        foreach (var file in files)
        {
            solved.Add((file.Path, file.Mode, string.Concat(file.Plain.SelectMany((text, i) => i < file.Conflicts.Count ? new[] { text, answers[next++] } : [text]))));
        }

        return await editor.WriteTreeAsync(repoPath, tree, solved, ct, objectFolder);
    }

    private async Task<(string Tree, IReadOnlyList<ConflictFile> Files)?> MergeAsync(string repoPath, string target, string source, string? objectFolder, CancellationToken ct)
    {
        var merge = await git.RunAsync(
            ["-c", "merge.conflictStyle=merge", "--git-dir", repoPath, "merge-tree", "--write-tree", "-z", "--name-only", "--messages", target, source], ct, objectFolder: objectFolder);
        if (merge.ExitCode != 1)
        {
            return null;
        }

        var (tree, conflicts) = MergePreview.ParseMergeTree(merge.Output);
        if (conflicts.Count is 0 or > MaxFiles || conflicts.Any(c => c.Kind != ConflictKind.Content))
        {
            return null;
        }

        var files = new List<ConflictFile>();
        foreach (var conflict in conflicts)
        {
            if (await editor.FindAsync(repoPath, tree, conflict.Path, ct, objectFolder) is not var (mode, id)
                || await editor.ReadAsync(repoPath, id, ct, objectFolder) is not { } text || Parse(text, target, source) is not var (plain, sides))
            {
                return null;
            }

            files.Add(new ConflictFile(conflict.Path, mode, plain, sides));
        }

        return files.Sum(f => f.Conflicts.Count) <= MaxConflicts ? (tree, files) : null;
    }

    /// <summary>
    /// Takes a file with git's marks apart. The first and the last mark of each conflict have an id, so no line of a file is taken for
    /// one, unless somebody wrote it there on purpose; then two follow each other. The mark in the middle has no id. If several lines could be
    /// one of them, the answer is null.
    /// </summary>
    public static (IReadOnlyList<string> Plain, IReadOnlyList<ConflictSides> Conflicts)? Parse(string text, string target, string source)
    {
        var (start, end) = ("<<<<<<< " + target, ">>>>>>> " + source);
        var (plain, conflicts) = (new List<string>(), new List<ConflictSides>());
        var lines = TreeEditor.Split(text);
        var from = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            if (!lines[i].StartsWith(start, StringComparison.Ordinal))
            {
                continue;
            }

            var last = lines.FindIndex(i, line => line.StartsWith(end, StringComparison.Ordinal));
            var middles = last < 0 ? [] : Enumerable.Range(i, last - i).Where(at => lines[at].TrimEnd('\n').TrimEnd('\r') == "=======").ToList();
            if (middles is not [var middle] || lines.FindIndex(i + 1, last - i - 1, line => line.StartsWith(start, StringComparison.Ordinal)) >= 0)
            {
                return null;
            }

            plain.Add(string.Concat(lines[from..i]));
            conflicts.Add(new ConflictSides(string.Concat(lines[(i + 1)..middle]), string.Concat(lines[(middle + 1)..last])));
            (from, i) = (last + 1, last);
        }

        plain.Add(string.Concat(lines[from..]));

        // An end that is left over: one of them was in the file, and what stands between them could belong to either side.
        if (lines.Count(line => line.StartsWith(end, StringComparison.Ordinal)) > conflicts.Count)
        {
            return null;
        }

        return conflicts.Count > 0 ? (plain, conflicts) : null;
    }
}
