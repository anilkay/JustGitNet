using System.Globalization;

namespace JustGitNet.Git;

public sealed record BranchInfo(string Name, string Tip, string Subject, DateTimeOffset CommittedAt, bool IsDefault);

public sealed record CommitInfo(string Id, string Author, DateTimeOffset CommittedAt, string Subject)
{
    /// <summary>Others whom the message names as authors.</summary>
    public IReadOnlyList<string> CoAuthors { get; init; } = [];
}

/// <summary>Text is the beginning of the whole message.</summary>
public sealed record CommitMessage(CommitInfo Info, string Text);

/// <summary>
/// Commit is null if the tag marks something else. Message is what was written when it was made, and empty for a tag that
/// is only a name. The time is the tag's own, or else its commit's.
/// </summary>
public sealed record TagInfo(string Name, string? Commit, string Subject, string Message, DateTimeOffset CreatedAt);

/// <summary>One commit with the rest of its message and the commits it was made from.</summary>
public sealed record CommitDetail(CommitInfo Info, IReadOnlyList<string> Parents, string Body);

/// <summary>Graph has a row for each item, or none when the page is too far down to draw it.</summary>
public sealed record CommitPage(IReadOnlyList<CommitInfo> Items, bool HasNext, IReadOnlyList<GraphRow> Graph);

/// <summary>Reads what the pages show from a repository.</summary>
public sealed class GitReader(GitRunner git, ILogger<GitReader> logger)
{
    private const string BranchPrefix = "refs/heads/";

    /// <summary>What Read takes: as many fields as InfoFields tells.</summary>
    private const string InfoFormat = $"%H%x00%an%x00%ct%x00%s%x00{CoAuthors.Format}";

    private const int InfoFields = 5;

    // Commits carry whatever time their author's clock or tools claim.
    private const long MaxUnixSeconds = 253402300799;

    // The first line of a message, or a name, can be as long as its author likes.
    private const int MaxTextLength = 200;

    /// <summary>Drawing a page needs everything above it, so it stops at some depth.</summary>
    public const int MaxGraphDepth = 10_000;

    // Git has to walk past all that is skipped. Whoever wants to go further back has a clone.
    private const int MaxSkip = 100_000;

    // Both can be as long as whoever pushed them likes.
    private const int MaxMessageLength = 64 * 1024;
    private const int MaxDiffLength = 4 * 1024 * 1024;
    private const int MaxPathLength = 4096;

    /// <summary>The newest are listed. More are of no use on a page.</summary>
    public const int MaxTags = 500;

    public const int MaxNewCommits = 100;

    private const int MaxTagsLength = 1024 * 1024;

    // As long as the longest ref name a push may contain.
    private const int MaxFieldLength = 1024;

    /// <summary>The default branch first, then the most recently changed ones.</summary>
    public async Task<IReadOnlyList<BranchInfo>> ListBranchesAsync(string repoPath, CancellationToken ct = default)
    {
        var head = await ReadHeadAsync(repoPath, ct);
        var lines = await RunAsync(
            repoPath, ct, "for-each-ref", "--format=%(refname)%00%(objectname)%00%(committerdate:unix)%00%(subject)", BranchPrefix);
        return lines.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\0'))
            .Select(f => new BranchInfo(f[0][BranchPrefix.Length..], f[1], Shorten(f[3]), ParseTime(f[2]), IsDefault: f[0] == head))
            .OrderByDescending(branch => branch.IsDefault)
            .ThenByDescending(branch => branch.CommittedAt)
            .ThenBy(branch => branch.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The newest first; IsCut tells that there are older ones.</summary>
    public async Task<(IReadOnlyList<TagInfo> Tags, bool IsCut)> ListTagsAsync(string repoPath, CancellationToken ct = default)
    {
        const string prefix = "refs/tags/";
        const int fields = 8;
        var result = await git.RunAsync(
            [
                "--git-dir", repoPath, "for-each-ref", "--sort=-version:refname", "--sort=-creatordate", Invariant($"--count={MaxTags + 1}"),
                "--format=%(refname)%00%(objecttype)%00%(objectname)%00%(*objecttype)%00%(*objectname)%00%(creatordate:unix)%00%(contents:subject)%00%(contents:body)%00",
                prefix,
            ],
            ct, MaxFieldLength, MaxTagsLength);
        if (!result.IsCut && result.ExitCode != 0)
        {
            throw new InvalidOperationException($"git for-each-ref failed: {result.Error.Trim()}");
        }

        var tags = new List<TagInfo>();
        foreach (var f in result.Output.Split('\0').Chunk(fields).Where(f => f.Length == fields))
        {
            // Each line ends after its last field, so the next one begins with a line break.
            var name = f[0].TrimStart('\n')[prefix.Length..];
            var isAnnotated = f[1] == "tag";
            var commit = isAnnotated ? (f[3] == "commit" ? f[4] : null) : f[1] == "commit" ? f[2] : null;
            tags.Add(new TagInfo(name, commit, Shorten(f[6]), isAnnotated ? f[7].Trim() : "", ParseTime(f[5])));
        }

        return ([.. tags.Take(MaxTags)], result.IsCut || tags.Count > MaxTags);
    }

    /// <summary>
    /// One page, counted from 1, of the history that ends at a commit, up to MaxSkip commits back. The tip must be an id taken from
    /// ListBranchesAsync, never text from a user: git would read "--all" as an option.
    /// </summary>
    public async Task<CommitPage> ListCommitsAsync(
        string repoPath, string tip, int page, int pageSize = 50, CancellationToken ct = default)
    {
        var skip = (page - 1L) * pageSize;
        if (skip > MaxSkip)
        {
            return new CommitPage([], HasNext: false, []);
        }

        // One more than needed tells whether another page follows.
        const int fields = InfoFields + 1;
        var output = await RunAsync(
            repoPath, ct, "log", "-z", $"--format=%P%x00{InfoFormat}", Invariant($"--skip={skip}"), Invariant($"-n{pageSize + 1}"), tip, "--");
        var rows = output.Split('\0').Chunk(fields).Where(f => f.Length == fields).ToList();
        var commits = rows.Take(pageSize)
            .Select(f => Read(f.AsSpan(1)))
            .ToList();
        var links = rows.Take(pageSize).Select(f => ParseLink(f[1], f[0]));
        return new CommitPage(commits, HasNext: rows.Count > pageSize && skip + pageSize <= MaxSkip, await DrawAsync(repoPath, tip, (int)skip, links, ct));
    }

    private async Task<IReadOnlyList<GraphRow>> DrawAsync(
        string repoPath, string tip, int skip, IEnumerable<CommitLink> page, CancellationToken ct)
    {
        if (skip > MaxGraphDepth)
        {
            return [];
        }

        // The lines that enter the page come from the commits above it.
        var above = skip == 0
            ? []
            : (await RunAsync(repoPath, ct, "log", "--format=%H %P", Invariant($"-n{skip}"), tip, "--"))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(' ', 2))
                .Select(f => ParseLink(f[0], f[1]));
        return CommitGraph.Draw(above.Concat(page)).Skip(skip).ToList();
    }

    // Of a merge with very many parents the last id may be cut.
    private static CommitLink ParseLink(string id, string parents) =>
        new(id, parents.Split(' ').Where(parent => parent.Length == id.Length).ToList());

    /// <summary>
    /// The commit with this full id, or null. Commits that no branch or tag leads to are not found either:
    /// they were taken back, and cannot be cloned.
    /// </summary>
    public async Task<CommitDetail?> FindCommitAsync(string repoPath, string id, CancellationToken ct = default)
    {
        // The text comes from the address. Nothing but an id may reach git.
        if (id.Length is not (40 or 64) || !id.All(char.IsAsciiHexDigitLower))
        {
            return null;
        }

        // Fails if there is no such object or if it is not a commit.
        var refs = await git.RunAsync(
            ["--git-dir", repoPath, "for-each-ref", "--count=1", $"--contains={id}", "--format=%(refname)", BranchPrefix, "refs/tags/"], ct);
        if (refs.ExitCode != 0 || refs.Output.Length == 0)
        {
            return null;
        }

        const int fields = InfoFields + 2;
        var result = await git.RunAsync(
            ["--git-dir", repoPath, "log", "-1", $"--format={InfoFormat}%x00%P%x00%b", id, "--"], ct, MaxFieldLength, MaxMessageLength);
        var f = result.Output.Split('\0', fields);
        if (f.Length < fields || f[0] != id)
        {
            return null;
        }

        var body = f[^1].Trim('\n', '\r');
        return new CommitDetail(
            Read(f), ParseLink(id, f[InfoFields]).Parents, result.IsCut ? body + "…" : body);
    }

    /// <summary>What a commit changed. For a merge, what it brought to the branch it was made on.</summary>
    public async Task<CommitDiff> ReadDiffAsync(string repoPath, CommitDetail commit, CancellationToken ct = default)
    {
        string[] range = commit.Parents.Count == 0 ? ["--root", commit.Info.Id] : [commit.Parents[0], commit.Info.Id];
        var result = await CompareAsync(repoPath, range, objectFolder: null, ct);
        return CommitDiff.Parse(result.Output, result.IsCut);
    }

    /// <summary>
    /// The newest commits up to a tip that changed a file, without those that deleted it. A file that was renamed starts
    /// with its new name. The tip must be an id taken from git; the path may be any text.
    /// </summary>
    public async Task<IReadOnlyList<CommitInfo>> ListChangesAsync(
        string repoPath, string tip, string path, int limit, CancellationToken ct = default)
    {
        var output = await RunAsync(
            repoPath, ct, "log", "-z", "-s", "--diff-filter=d", "--diff-merges=first-parent", $"--format={InfoFormat}", Invariant($"-n{limit}"),
            tip, "--", path);
        return ReadAll(output).ToList();
    }

    /// <summary>Who wrote the commits up to a tip, and when. The tip must be an id taken from git.</summary>
    public async Task<CommitStats> CountCommitsAsync(string repoPath, string tip, DateTimeOffset now, CancellationToken ct = default)
    {
        // One more than is counted tells whether there are others.
        var result = await git.RunAsync(
            ["--git-dir", repoPath, "log", $"--format=%an%x00%at%x00%ad%x00{CoAuthors.Format}", "--date=format:%u %H", Invariant($"-n{CommitStats.MaxCommits + 1}"), tip, "--"], ct, MaxTextLength);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"git log failed: {result.Error.Trim()}");
        }

        var lines = result.Output.TrimEnd('\n').Split('\n');
        var isCut = lines.Length > CommitStats.MaxCommits;
        return CommitStats.Parse(isCut ? string.Join('\n', lines[..CommitStats.MaxCommits]) : result.Output, now, isCut);
    }

    /// <summary>
    /// How many lines the commits up to a tip added and removed in the last year, without those of merges, which others wrote.
    /// Null if there is too much of it. The tip must be an id taken from git.
    /// </summary>
    public async Task<LineStats?> CountLinesAsync(string repoPath, string tip, DateTimeOffset now, CancellationToken ct = default)
    {
        // By the time of the commit, which is never before that of the work in it unless a clock was wrong.
        var since = new DateTimeOffset(CommitStats.FirstMonday(now), TimeOnly.MinValue, TimeSpan.Zero).ToUnixTimeSeconds();
        var result = await git.RunAsync(
            ["--git-dir", repoPath, "log", "--format=%x00%at", "--numstat", "--no-merges", Invariant($"--since-as-filter={since}"), Invariant($"-n{CommitStats.MaxCommits}"), tip, "--"],
            ct, MaxPathLength, cutAt: MaxDiffLength);
        return result.IsCut ? null
            : result.ExitCode != 0 ? throw new InvalidOperationException($"git log failed: {result.Error.Trim()}")
            : LineStats.Parse(result.Output, now);
    }

    /// <summary>The newest commits behind these ids whose message matches, whatever the case. The option tells git how to read the pattern.</summary>
    public async Task<IReadOnlyList<CommitMessage>> FindMessagesAsync(
        string repoPath, IReadOnlyCollection<string> tips, string option, string pattern, int limit, CancellationToken ct = default)
    {
        const int fields = InfoFields + 1;
        var result = await git.RunAsync(
            ["--git-dir", repoPath, "log", "-z", $"--format={InfoFormat}%x00%B", "-i", option, $"--grep={pattern}", Invariant($"-n{limit}"), "--stdin"],
            ct, MaxMessageLength, input: string.Concat(tips.Select(id => id + "\n")));
        return result.ExitCode != 0
            ? throw new InvalidOperationException($"git log failed: {result.Error.Trim()}")
            : result.Output.Split('\0').Chunk(fields).Where(f => f.Length == fields)
                .Select(f => new CommitMessage(Read(f), f[InfoFields])).ToList();
    }

    /// <summary>What there is to say about commits whose ids were taken from git.</summary>
    public async Task<IReadOnlyDictionary<string, CommitInfo>> DescribeAsync(string repoPath, IReadOnlyCollection<string> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0)
        {
            return new Dictionary<string, CommitInfo>();
        }

        var result = await git.RunAsync(
            ["--git-dir", repoPath, "log", "-z", "--no-walk=unsorted", $"--format={InfoFormat}", "--stdin"], ct, MaxFieldLength, input: string.Concat(ids.Select(id => id + "\n")));
        return result.ExitCode != 0
            ? throw new InvalidOperationException($"git log failed: {result.Error.Trim()}")
            : ReadAll(result.Output).ToDictionary(commit => commit.Id);
    }

    /// <summary>
    /// For each of the first lines of a file, the id of the commit it came with, as "git blame" finds it. The commit must be
    /// an id taken from git, and have the file.
    /// </summary>
    public async Task<IReadOnlyList<string?>> FindOriginsAsync(
        string repoPath, string commit, string path, int lineCount, CancellationToken ct = default)
    {
        var origins = new string?[lineCount];
        if (lineCount == 0)
        {
            return origins;
        }

        // Prints "{id} {line back then} {line now} {how many}" for each group of lines, and facts that begin with their names.
        var output = await RunAsync(repoPath, ct, "blame", "--incremental", Invariant($"-L1,{lineCount}"), commit, "--", path);
        foreach (var fields in output.Split('\n').Select(line => line.Split(' ')))
        {
            if (fields.Length == 4 && fields[0].Length == commit.Length && fields[0].All(char.IsAsciiHexDigitLower)
                && int.TryParse(fields[2], CultureInfo.InvariantCulture, out var first) && int.TryParse(fields[3], CultureInfo.InvariantCulture, out var count))
            {
                Array.Fill(origins, fields[0], first - 1, Math.Min(count, lineCount - first + 1));
            }
        }

        return origins;
    }

    /// <summary>
    /// What merging one branch into another would do. Nothing is merged, and the repository is not written to.
    /// </summary>
    public async Task<MergePreview> PreviewMergeAsync(
        string repoPath, BranchInfo branch, BranchInfo into, CancellationToken ct = default)
    {
        var counts = (await RunAsync(repoPath, ct, "rev-list", "--count", "--left-right", $"{into.Tip}...{branch.Tip}", "--")).Split('\t');
        var preview = new MergePreview(
            Ahead: int.Parse(counts[1], CultureInfo.InvariantCulture), Behind: int.Parse(counts[0], CultureInfo.InvariantCulture),
            IsRelated: true, [], CommitDiff.None);
        if (preview.Ahead == 0)
        {
            return preview;
        }

        if (await FindCommonAsync(repoPath, into.Tip, branch.Tip, ct) is null)
        {
            return preview with { IsRelated = false };
        }

        var (conflicts, diff) = await CombineAsync(repoPath, into, branch.Tip, branch.Name, commit: null, ct);
        return preview with { Conflicts = conflicts, Diff = diff };
    }

    /// <summary>
    /// How many commits one side has that the other lacks; null if the two have no common commit, and git would refuse to
    /// merge them. All ids must be taken from git.
    /// </summary>
    public async Task<int?> CountMissingAsync(string repoPath, string from, string into, CancellationToken ct = default)
    {
        var count = int.Parse(await RunAsync(repoPath, ct, "rev-list", "--count", from, "^" + into, "--"), CultureInfo.InvariantCulture);
        return count == 0 || await FindCommonAsync(repoPath, into, from, ct) is not null ? count : null;
    }

    /// <summary>The commits, the newest first, that one id has and the other lacks, and whether there are more.</summary>
    public async Task<(IReadOnlyList<CommitInfo> Commits, bool HasMore)> ListBetweenAsync(
        string repoPath, string from, string into, int limit, CancellationToken ct = default)
    {
        var output = await RunAsync(repoPath, ct, "log", "-z", $"--format={InfoFormat}", Invariant($"-n{limit + 1}"), from, "^" + into, "--");
        var commits = ReadAll(output).ToList();
        return ([.. commits.Take(limit)], commits.Count > limit);
    }

    /// <summary>What one side changed since the two parted, and where that was.</summary>
    public async Task<(string Start, CommitDiff Diff)?> ReadChangesSinceAsync(string repoPath, string from, string into, CancellationToken ct = default)
    {
        if (await FindCommonAsync(repoPath, into, from, ct) is not { } start)
        {
            return null;
        }

        var result = await CompareAsync(repoPath, [start, from], objectFolder: null, ct);
        return (start, CommitDiff.Parse(result.Output, result.IsCut));
    }

    /// <summary>Which of these commits a branch did not have before and has now.</summary>
    public async Task<IReadOnlySet<string>> ListArrivedAsync(
        string repoPath, string oldTip, string newTip, IReadOnlyCollection<string> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0)
        {
            return new HashSet<string>();
        }

        var arrived = (await RunAsync(repoPath, ct, "rev-list", newTip, "^" + oldTip, "--")).Split('\n').ToHashSet(StringComparer.Ordinal);
        return ids.Where(arrived.Contains).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// The commits, the newest first, that came to a branch since it was at an older one. What the other branch has does
    /// not count, nor what is the same as before under another id, after a rebase. Null if git no longer has the older one.
    /// </summary>
    public async Task<(IReadOnlyList<CommitInfo> Commits, bool HasMore)?> ListNewAsync(
        string repoPath, string old, BranchInfo branch, BranchInfo into, int limit, CancellationToken ct = default)
    {
        if ((await git.RunAsync(["--git-dir", repoPath, "cat-file", "-e", old + "^{commit}"], ct)).ExitCode != 0)
        {
            return null;
        }

        var output = await RunAsync(
            repoPath, ct, "log", "-z", "--cherry-pick", "--right-only", "--no-merges", $"--format={InfoFormat}",
            Invariant($"-n{limit + 1}"), $"{old}...{branch.Tip}", "^" + into.Tip, "--");
        var commits = ReadAll(output).ToList();
        return ([.. commits.Take(limit)], commits.Count > limit);
    }

    /// <summary>
    /// What a merge of the branch would bring now, compared with what it would have brought when the branch was at an
    /// older commit. So what came from the other branch, by a merge or a rebase, is not in it.
    /// </summary>
    public async Task<PullProgress?> ReadProgressAsync(string repoPath, string old, BranchInfo branch, BranchInfo into, CancellationToken ct = default)
    {
        if (await ListNewAsync(repoPath, old, branch, into, MaxNewCommits, ct) is not var (commits, hasMore))
        {
            return null;
        }

        await using var objects = await TemporaryObjects.CreateAsync(repoPath, logger, ct);
        var trees = await Task.WhenAll(MergeAsync(old), MergeAsync(branch.Tip));
        var isClean = trees is [not null, not null];
        var result = await CompareAsync(repoPath, isClean ? [trees[0]!, trees[1]!] : [old, branch.Tip], objects.Folder, ct);
        return new PullProgress(branch.Tip, commits, hasMore, CommitDiff.Parse(result.Output, result.IsCut), isClean);

        // Null if there is a conflict, or nothing in common.
        async Task<string?> MergeAsync(string tip)
        {
            var merge = await git.RunAsync(
                ["--git-dir", repoPath, "merge-tree", "--write-tree", "--no-messages", into.Tip, tip], ct, objectFolder: objects.Folder);
            return merge.ExitCode == 0 ? merge.Output.Trim() : null;
        }
    }

    private async Task<string?> FindCommonAsync(string repoPath, string one, string other, CancellationToken ct)
    {
        // Prints nothing if the two have no common commit. "git merge" refuses to join such branches.
        var common = await git.RunAsync(["--git-dir", repoPath, "merge-base", one, other], ct);
        return common switch
        {
            { ExitCode: 0 } => common.Output.Trim(),
            { ExitCode: 1, Output.Length: 0 } => null,
            _ => throw new InvalidOperationException($"git merge-base failed: {common.Error.Trim()}"),
        };
    }

    /// <summary>
    /// The newest commits of a branch that another one lacks, as "git cherry" finds them: without merges, and with a
    /// mark on those whose change the other branch already has under another id.
    /// </summary>
    public async Task<MissingCommits> ListMissingAsync(
        string repoPath, BranchInfo branch, BranchInfo into, int limit = 200, CancellationToken ct = default)
    {
        const int fields = InfoFields + 1;
        var output = await RunAsync(
            repoPath, ct, "log", "-z", "--cherry-mark", "--right-only", "--no-merges", $"--format=%m%x00{InfoFormat}",
            Invariant($"-n{limit + 1}"), $"{into.Tip}...{branch.Tip}", "--");
        var rows = output.Split('\0').Chunk(fields).Where(f => f.Length == fields).ToList();
        return new MissingCommits(
            rows.Take(limit).Select(f => new MissingCommit(Read(f.AsSpan(1)), IsTaken: f[0] == "=")).ToList(),
            HasMore: rows.Count > limit);
    }

    /// <summary>The names of the branches that do not contain a commit. The id must be one FindCommitAsync has found.</summary>
    public async Task<IReadOnlySet<string>> ListBranchesWithoutAsync(string repoPath, string id, CancellationToken ct = default) =>
        (await RunAsync(repoPath, ct, "for-each-ref", $"--no-contains={id}", "--format=%(refname)", BranchPrefix))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(name => name[BranchPrefix.Length..])
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// What "git cherry-pick" of a commit would do to a branch; for a merge, with "-m 1". Nothing is picked, and the
    /// repository is not written to.
    /// </summary>
    public async Task<PickPreview> PreviewPickAsync(string repoPath, CommitDetail commit, BranchInfo into, CancellationToken ct = default)
    {
        var (conflicts, diff) = await CombineAsync(repoPath, into, commit.Info.Id, commit.Info.Id[..7], commit, ct);
        return new PickPreview(conflicts, diff);
    }

    /// <summary>
    /// Merges something into a branch, outside the repository, and compares the result with the branch. Given a commit,
    /// only what that one changed is merged; otherwise everything since the two sides parted.
    /// </summary>
    private async Task<(IReadOnlyList<MergeConflict> Conflicts, CommitDiff Diff)> CombineAsync(
        string repoPath, BranchInfo into, string theirs, string theirName, CommitDetail? commit, CancellationToken ct)
    {
        // Git has to write the merged files somewhere to compare them.
        await using var objects = await TemporaryObjects.CreateAsync(repoPath, logger, ct);
        string[] start = commit switch
        {
            null => [],
            { Parents: [var parent, ..] } => [$"--merge-base={parent}"],
            _ => [$"--merge-base={await CreateEmptyCommitAsync(repoPath, objects.Folder, ct)}"],
        };
        var merge = await git.RunAsync(
            ["--git-dir", repoPath, "merge-tree", "--write-tree", "-z", "--name-only", "--messages", .. start, into.Tip, theirs],
            ct, MaxFieldLength, MaxDiffLength, objects.Folder);
        if (!merge.IsCut && merge.ExitCode is not (0 or 1))
        {
            throw new InvalidOperationException($"git merge-tree failed: {merge.Error.Trim()}");
        }

        var (tree, conflicts) = MergePreview.ParseMergeTree(merge.Output);
        var result = await CompareAsync(repoPath, [into.Tip, tree], objects.Folder, ct);

        // Git was given ids, and marks the two sides of a conflict with them.
        var output = conflicts.Count == 0
            ? result.Output
            : result.Output.Replace("\n+<<<<<<< " + into.Tip, "\n+<<<<<<< " + into.Name, StringComparison.Ordinal)
                .Replace("\n+>>>>>>> " + theirs, "\n+>>>>>>> " + theirName, StringComparison.Ordinal);
        return (conflicts, CommitDiff.Parse(output, result.IsCut));
    }

    /// <summary>What came before a first commit. Git before 2.45 compares with commits only, not with an empty tree.</summary>
    private async Task<string> CreateEmptyCommitAsync(string repoPath, string objectFolder, CancellationToken ct)
    {
        async Task<string> WriteAsync(params string[] args)
        {
            var result = await git.RunAsync(
                ["-c", "user.name=JustGitNet", "-c", "user.email=justgitnet@localhost", "--git-dir", repoPath, .. args], ct, objectFolder: objectFolder);
            return result.ExitCode == 0
                ? result.Output.Trim()
                : throw new InvalidOperationException($"git {args[0]} failed: {result.Error.Trim()}");
        }

        // It reads the list of files from its input, which is empty.
        var tree = await WriteAsync("mktree");
        return await WriteAsync("commit-tree", "-m", "empty", tree);
    }

    private async Task<GitResult> CompareAsync(string repoPath, string[] range, string? objectFolder, CancellationToken ct)
    {
        // Comparing very large files takes long, so git is told to treat them as binary.
        var result = await git.RunAsync(
            [
                "-c", "core.bigFileThreshold=1m", "-c", "core.quotePath=false", "--git-dir", repoPath,
                "diff-tree", "--no-commit-id", "--numstat", "-p", "-M", "--no-color", "--no-ext-diff", "--no-textconv", .. range, "--",
            ],
            ct, MaxFieldLength, MaxDiffLength, objectFolder);
        return result.IsCut || result.ExitCode == 0
            ? result
            : throw new InvalidOperationException($"git diff-tree failed: {result.Error.Trim()}");
    }

    /// <summary>
    /// Points HEAD at an existing branch if its own does not exist. Without this, a repository whose
    /// first push was "master" would clone as an empty folder.
    /// </summary>
    public async Task FixHeadAsync(string repoPath, CancellationToken ct = default)
    {
        var head = await ReadHeadAsync(repoPath, ct);
        var branches = (await RunAsync(repoPath, ct, "for-each-ref", "--format=%(refname)", BranchPrefix))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (branches.Length == 0 || branches.Contains(head))
        {
            return;
        }

        string[] preferred = [BranchPrefix + "main", BranchPrefix + "master"];
        var target = preferred.FirstOrDefault(branches.Contains) ?? branches.Order(StringComparer.Ordinal).First();
        await RunAsync(repoPath, ct, "symbolic-ref", "HEAD", target);
    }

    /// <summary>The full name of the default branch.</summary>
    public async Task<string> ReadHeadAsync(string repoPath, CancellationToken ct = default) =>
        (await RunAsync(repoPath, ct, "symbolic-ref", "HEAD")).Trim();

    /// <summary>Whether the newer commit has a merge in its history that the older one does not have. Both must be ids.</summary>
    public async Task<bool> HasMergeAsync(string repoPath, string olderId, string newerId, CancellationToken ct = default) =>
        (await RunAsync(repoPath, ct, "rev-list", "--merges", "-n1", newerId, "^" + olderId, "--")).Length > 0;

    internal static string Shorten(string text, int limit = MaxTextLength)
    {
        if (text.Length <= limit)
        {
            return text;
        }

        // Not in the middle of a character that takes two places.
        var end = char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit;
        return text[..end] + "…";
    }

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);

    private static CommitInfo Read(ReadOnlySpan<string> f) =>
        new(f[0], Shorten(f[1]), ParseTime(f[2]), Shorten(f[3])) { CoAuthors = CoAuthors.Parse(f[4], f[1]) };

    /// <summary>Of what "git log -z" printed with InfoFormat alone.</summary>
    private static IEnumerable<CommitInfo> ReadAll(string output) =>
        output.Split('\0').Chunk(InfoFields).Where(f => f.Length == InfoFields).Select(f => Read(f));

    private static DateTimeOffset ParseTime(string unixSeconds) =>
        long.TryParse(unixSeconds, CultureInfo.InvariantCulture, out var seconds) && seconds is >= 0 and <= MaxUnixSeconds
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : DateTimeOffset.UnixEpoch;

    private async Task<string> RunAsync(string repoPath, CancellationToken ct, params string[] args)
    {
        var result = await git.RunAsync(["--git-dir", repoPath, "--literal-pathspecs", .. args], ct, MaxFieldLength);
        return result.ExitCode == 0
            ? result.Output
            : throw new InvalidOperationException($"git {args[0]} failed: {result.Error.Trim()}");
    }
}
