using System.Globalization;

namespace JustGitNet.Git;

public sealed record BranchInfo(string Name, string Tip, string Subject, DateTimeOffset CommittedAt, bool IsDefault);

public sealed record CommitInfo(string Id, string Author, DateTimeOffset CommittedAt, string Subject);

/// <summary>One commit with the rest of its message and the commits it was made from.</summary>
public sealed record CommitDetail(CommitInfo Info, IReadOnlyList<string> Parents, string Body);

/// <summary>Graph has a row for each item, or none when the page is too far down to draw it.</summary>
public sealed record CommitPage(IReadOnlyList<CommitInfo> Items, bool HasNext, IReadOnlyList<GraphRow> Graph);

/// <summary>Reads what the pages show from a repository.</summary>
public sealed class GitReader(GitRunner git)
{
    private const string BranchPrefix = "refs/heads/";

    // Commits carry whatever time their author's clock or tools claim.
    private const long MaxUnixSeconds = 253402300799;

    // The first line of a message, or a name, can be as long as its author likes.
    private const int MaxTextLength = 200;

    /// <summary>Drawing a page needs everything above it, so it stops at some depth.</summary>
    public const int MaxGraphDepth = 10_000;

    // Both can be as long as whoever pushed them likes.
    private const int MaxMessageLength = 64 * 1024;
    private const int MaxDiffLength = 4 * 1024 * 1024;

    // As long as the longest ref name a push may contain.
    private const int MaxFieldLength = 1024;

    /// <summary>The default branch first, then the most recently changed ones.</summary>
    public async Task<IReadOnlyList<BranchInfo>> ListBranchesAsync(string repoPath, CancellationToken ct = default)
    {
        var head = (await RunAsync(repoPath, ct, "symbolic-ref", "HEAD")).Trim();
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

    /// <summary>
    /// One page, counted from 1, of the history that ends at a commit. The tip must be an id taken from
    /// ListBranchesAsync, never text from a user: git would read "--all" as an option.
    /// </summary>
    public async Task<CommitPage> ListCommitsAsync(
        string repoPath, string tip, int page, int pageSize = 50, CancellationToken ct = default)
    {
        var skip = (page - 1L) * pageSize;
        if (skip > int.MaxValue)
        {
            return new CommitPage([], HasNext: false, []);
        }

        // One more than needed tells whether another page follows.
        const int fields = 5;
        var output = await RunAsync(
            repoPath, ct, "log", "-z", "--format=%H%x00%P%x00%an%x00%ct%x00%s", Invariant($"--skip={skip}"), Invariant($"-n{pageSize + 1}"), tip, "--");
        var rows = output.Split('\0').Chunk(fields).Where(f => f.Length == fields).ToList();
        var commits = rows.Take(pageSize)
            .Select(f => new CommitInfo(f[0], Shorten(f[2]), ParseTime(f[3]), Shorten(f[4])))
            .ToList();
        var links = rows.Take(pageSize).Select(f => ParseLink(f[0], f[1]));
        return new CommitPage(commits, HasNext: rows.Count > pageSize, await DrawAsync(repoPath, tip, (int)skip, links, ct));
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

        const int fields = 6;
        var result = await git.RunAsync(
            ["--git-dir", repoPath, "log", "-1", "--format=%H%x00%P%x00%an%x00%ct%x00%s%x00%b", id, "--"], ct, MaxFieldLength, MaxMessageLength);
        var f = result.Output.Split('\0', fields);
        if (f.Length < fields || f[0] != id)
        {
            return null;
        }

        var body = f[5].Trim('\n', '\r');
        return new CommitDetail(
            new CommitInfo(id, Shorten(f[2]), ParseTime(f[3]), Shorten(f[4])), ParseLink(id, f[1]).Parents, result.IsCut ? body + "…" : body);
    }

    /// <summary>What a commit changed. For a merge, what it brought to the branch it was made on.</summary>
    public async Task<CommitDiff> ReadDiffAsync(string repoPath, CommitDetail commit, CancellationToken ct = default)
    {
        // Comparing very large files takes long, so git is told to treat them as binary.
        string[] range = commit.Parents.Count == 0 ? ["--root", commit.Info.Id] : [commit.Parents[0], commit.Info.Id];
        var result = await git.RunAsync(
            [
                "-c", "core.bigFileThreshold=1m", "-c", "core.quotePath=false", "--git-dir", repoPath,
                "diff-tree", "--no-commit-id", "--numstat", "-p", "-M", "--no-color", "--no-ext-diff", "--no-textconv", .. range, "--",
            ],
            ct, MaxFieldLength, MaxDiffLength);
        return result.IsCut || result.ExitCode == 0
            ? CommitDiff.Parse(result.Output, result.IsCut)
            : throw new InvalidOperationException($"git diff-tree failed: {result.Error.Trim()}");
    }

    /// <summary>
    /// Points HEAD at an existing branch if its own does not exist. Without this, a repository whose
    /// first push was "master" would clone as an empty folder.
    /// </summary>
    public async Task FixHeadAsync(string repoPath, CancellationToken ct = default)
    {
        var head = (await RunAsync(repoPath, ct, "symbolic-ref", "HEAD")).Trim();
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

    private static string Shorten(string text)
    {
        if (text.Length <= MaxTextLength)
        {
            return text;
        }

        // Not in the middle of a character that takes two places.
        var end = char.IsHighSurrogate(text[MaxTextLength - 1]) ? MaxTextLength - 1 : MaxTextLength;
        return text[..end] + "…";
    }

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);

    private static DateTimeOffset ParseTime(string unixSeconds) =>
        long.TryParse(unixSeconds, CultureInfo.InvariantCulture, out var seconds) && seconds is >= 0 and <= MaxUnixSeconds
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : DateTimeOffset.UnixEpoch;

    private async Task<string> RunAsync(string repoPath, CancellationToken ct, params string[] args)
    {
        var result = await git.RunAsync(["--git-dir", repoPath, .. args], ct, MaxFieldLength);
        return result.ExitCode == 0
            ? result.Output
            : throw new InvalidOperationException($"git {args[0]} failed: {result.Error.Trim()}");
    }
}
