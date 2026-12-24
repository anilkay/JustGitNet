using System.Globalization;

namespace JustGitNet.Git;

/// <summary>Text is cut if the line is very long.</summary>
public sealed record FoundLine(int Number, string Text);

/// <summary>
/// A file whose content matches. Branches are those that have exactly this content at this path, in the order they were
/// given; the first is the one to link to. HasMore tells that it has more matching lines than these.
/// </summary>
public sealed record FoundFile(string Path, IReadOnlyList<string> Branches, IReadOnlyList<FoundLine> Lines, bool HasMore);

public sealed record FoundName(string Path, string Branch);

/// <summary>IsCut tells that there are more results than these. IsLate tells that time ran out, so some were never looked for.</summary>
public sealed record SearchResult(IReadOnlyList<FoundName> Names, IReadOnlyList<FoundFile> Files, bool IsCut, bool IsLate);

/// <summary>Finds a text in the files of one branch or of many, and in their names.</summary>
public sealed class CodeSearch(GitRunner git, ILogger<CodeSearch> logger) : IDisposable
{
    public const int MinQueryLength = 2;
    public const int MaxQueryLength = 200;
    public const int MaxFiles = 100;
    public const int MaxNames = 20;
    public const int MaxLinesPerFile = 10;
    public const int MaxLineLength = 500;

    /// <summary>Of more branches only the first are searched, which are the most recently changed ones.</summary>
    public const int MaxBranches = 500;

    private const int MaxOutput = 2 * 1024 * 1024;
    private const int MaxListOutput = 16 * 1024 * 1024 - 64 * 1024;

    // Names must come whole. As long as the longest path a system takes, after the commit's id.
    private const int MaxFieldLength = 4096 + 64;

    // A match far to the right is shown with this much before it.
    private const int LengthBefore = 80;

    private const string Missing = "0000000000000000000000000000000000000000";

    private static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(10);

    // Searching keeps a processor busy, and a push must not have to wait for one.
    private readonly SemaphoreSlim _turns = new(2);

    public void Dispose() => _turns.Dispose();

    /// <summary>What to search for, or null if it is too short or too long. Git would take each line for a text of its own.</summary>
    public static string? Clean(string? query)
    {
        var text = new string([.. (query ?? "").Select(c => char.IsControl(c) ? ' ' : c)]).Trim();
        return text.Length is >= MinQueryLength and <= MaxQueryLength ? text : null;
    }

    /// <summary>
    /// The query comes from Clean, the branches from GitReader; at least one. The first is searched completely. Of the others
    /// only the files that differ from it, and each content once, so many similar branches cost little more than one.
    /// </summary>
    public async Task<SearchResult> FindAsync(string repoPath, string query, IReadOnlyList<BranchInfo> branches, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(MaxTime);
        var first = branches[0];
        var others = branches.Skip(1).Take(MaxBranches - 1).ToList();
        var names = new List<FoundName>();
        var files = new List<FoundFile>();
        var isCut = branches.Count > MaxBranches;
        var isLate = false;
        var hasTurn = false;
        try
        {
            await _turns.WaitAsync(limit.Token);
            hasTurn = true;

            var listing = FindNamesAsync(repoPath, query, first, limit.Token);
            var searching = GrepAsync(repoPath, query, first.Tip, objectFolder: null, limit.Token);
            var comparing = CompareAsync(repoPath, first, others, limit.Token);
            var (found, isNameCut) = await listing;
            names.AddRange(found);
            var (inFirst, isFirstCut) = await searching;
            files.AddRange(inFirst.Select(file => new FoundFile(file.Name, [first.Name], file.Lines, file.HasMore)));
            var (differences, isListCut) = await comparing;
            isCut |= isNameCut || isFirstCut || isListCut;

            // A branch without a difference at a path has there what the first one has.
            var differing = differences.GroupBy(d => d.Path).ToDictionary(g => g.Key, g => g.Select(d => d.Branch).ToHashSet());
            for (var i = 0; i < files.Count; i++)
            {
                var set = differing.GetValueOrDefault(files[i].Path);
                files[i] = files[i] with { Branches = [first.Name, .. others.Select(b => b.Name).Where(b => set?.Contains(b) != true)] };
            }

            // In the order of the branches, so that the most recently changed one with a file is linked to.
            var order = others.Select((branch, i) => (branch.Name, i)).ToDictionary(b => b.Name, b => b.i);
            differences = [.. differences.OrderBy(d => order[d.Branch])];
            names.AddRange(differences.Where(d => d.IsNew && Matches(d.Path, query)).DistinctBy(d => d.Path).Select(d => new FoundName(d.Path, d.Branch)));
            var places = differences.Where(d => d.Blob is not null).ToLookup(d => d.Blob!);
            if (places.Count > 0 && files.Count <= MaxFiles)
            {
                var (more, isMoreCut) = await GrepAllAsync(repoPath, query, places.Select(p => p.Key), limit.Token);
                isCut |= isMoreCut;
                files.AddRange(more
                    .SelectMany(file => places[file.Name].GroupBy(d => d.Path)
                        .Select(place => new FoundFile(place.Key, [.. place.Select(d => d.Branch)], file.Lines, file.HasMore)))
                    .OrderBy(file => order[file.Branches[0]]).ThenBy(file => file.Path, StringComparer.Ordinal));
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogInformation("A search in {Path} took too long.", Path.GetFileName(repoPath));
            isLate = true;
        }
        finally
        {
            if (hasTurn)
            {
                _turns.Release();
            }
        }

        // A name that matches by itself comes before one that is only in a matching folder.
        var ordered = names.OrderBy(n => !Matches(n.Path[(n.Path.LastIndexOf('/') + 1)..], query)).ThenBy(n => n.Path.Length).ThenBy(n => n.Path, StringComparer.Ordinal);
        return new SearchResult([.. ordered.Take(MaxNames)], [.. files.Take(MaxFiles)], isCut || files.Count > MaxFiles || names.Count > MaxNames, isLate);
    }

    /// <summary>Where the query is in a line, to mark it. Empty if it was found by rules that only git has.</summary>
    public static IEnumerable<Range> Find(string line, string query)
    {
        for (var at = 0; (at = line.IndexOf(query, at, StringComparison.OrdinalIgnoreCase)) >= 0; at += query.Length)
        {
            yield return at..(at + query.Length);
        }
    }

    private static bool Matches(string path, string query) => path.Contains(query, StringComparison.OrdinalIgnoreCase);

    private async Task<(IReadOnlyList<FoundName> Names, bool IsCut)> FindNamesAsync(string repoPath, string query, BranchInfo branch, CancellationToken ct)
    {
        var result = await git.RunAsync(["--git-dir", repoPath, "ls-tree", "-r", "-z", "--name-only", branch.Tip, "--"], ct, cutAt: MaxListOutput);
        ThrowIfFailed(result, "ls-tree", 0);
        return ([.. result.Output.Split('\0').SkipLast(1).Where(path => Matches(path, query)).Select(path => new FoundName(path, branch.Name))], result.IsCut);
    }

    /// <summary>Blob is null if the branch has no file at the path. IsNew tells that the first branch has nothing there, but this one has.</summary>
    private sealed record Difference(string Branch, string Path, string? Blob, bool IsNew);

    private async Task<(IReadOnlyList<Difference> Differences, bool IsCut)> CompareAsync(
        string repoPath, BranchInfo first, IReadOnlyList<BranchInfo> others, CancellationToken ct)
    {
        var tips = others.Where(b => b.Tip != first.Tip).ToLookup(b => b.Tip, b => b.Name);
        if (tips.Count == 0)
        {
            return ([], false);
        }

        // "commit parent" compares the first with the second, whether it is its parent or not.
        var result = await git.RunAsync(
            ["--git-dir", repoPath, "diff-tree", "--stdin", "-r", "-z", "--no-renames", "--raw"], ct, cutAt: MaxListOutput,
            input: string.Concat(tips.Select(tip => $"{tip.Key} {first.Tip}\n")));
        ThrowIfFailed(result, "diff-tree", 0);

        // The commit's id, then for each path ":100644 100644 {before} {after} M" and the path.
        var fields = result.Output.Split('\0');
        var differences = new List<Difference>();
        var commit = "";
        for (var i = 0; i < fields.Length - 1; i++)
        {
            if (!fields[i].StartsWith(':'))
            {
                commit = fields[i];
            }
            else if (i + 1 < fields.Length - 1)
            {
                var change = fields[i].Split(' ');
                var path = fields[++i];

                // Links and submodules are not searched on the first branch either.
                var blob = change[1].StartsWith("100", StringComparison.Ordinal) ? change[3] : null;
                differences.AddRange(tips[commit].Select(branch => new Difference(branch, path, blob, IsNew: change[2] == Missing && change[3] != Missing)));
            }
        }

        return (differences, result.IsCut);
    }

    private sealed record Hit(string Name, List<FoundLine> Lines, bool HasMore);

    /// <summary>
    /// Searches files by their ids, which are then the names. Git is given one folder with all of them: it takes much longer to
    /// find each id when it is told them one by one.
    /// </summary>
    private async Task<(IReadOnlyList<Hit> Hits, bool IsCut)> GrepAllAsync(string repoPath, string query, IEnumerable<string> blobs, CancellationToken ct)
    {
        await using var objects = await TemporaryObjects.CreateAsync(repoPath, logger, ct);
        var tree = await git.RunAsync(
            ["--git-dir", repoPath, "mktree", "--missing"], ct, objectFolder: objects.Folder, input: string.Concat(blobs.Select(id => $"100644 blob {id}\t{id}\n")));
        ThrowIfFailed(tree, "mktree", 0);
        return await GrepAsync(repoPath, query, tree.Output.Trim(), objects.Folder, ct);
    }

    /// <summary>Searches everything in a commit or folder.</summary>
    private async Task<(IReadOnlyList<Hit> Hits, bool IsCut)> GrepAsync(string repoPath, string query, string where, string? objectFolder, CancellationToken ct)
    {
        // Git quotes a fixed text with "\Q...\E" for its pattern library, so a "\E" in it would end that and begin a pattern.
        var isSafe = !query.Contains("\\E", StringComparison.Ordinal);
        var result = await git.RunAsync(
            [
                "--git-dir", repoPath, "grep", "-z", "-n", "-I", "-i", isSafe ? "--fixed-strings" : "--basic-regexp", "--no-color", "--threads=2",
                string.Create(CultureInfo.InvariantCulture, $"--max-count={MaxLinesPerFile + 1}"), "-e", isSafe ? query : Escape(query), where, "--",
            ],
            ct, maxField: MaxFieldLength, cutAt: MaxOutput, objectFolder);
        ThrowIfFailed(result, "grep", 1);

        // "{id}:{path} NUL {number} NUL {line}"
        var hits = new Dictionary<string, Hit>();
        var output = result.Output.AsSpan();
        while (output.IndexOf('\0') is var nameEnd and >= 0)
        {
            var name = output[..nameEnd];
            name = name[(name.IndexOf(':') + 1)..];
            output = output[(nameEnd + 1)..];
            var numberEnd = output.IndexOf('\0');
            var lineEnd = numberEnd < 0 ? -1 : output[numberEnd..].IndexOf('\n');
            if (lineEnd < 0)
            {
                break; // Cut here.
            }

            var number = int.Parse(output[..numberEnd], CultureInfo.InvariantCulture);
            var line = output[(numberEnd + 1)..(numberEnd + lineEnd)];
            output = output[(numberEnd + lineEnd + 1)..];
            var key = name.ToString();
            var hit = hits.GetValueOrDefault(key) ?? new Hit(key, [], HasMore: false);
            if (hit.Lines.Count < MaxLinesPerFile)
            {
                hit.Lines.Add(new FoundLine(number, Shorten(line.TrimEnd('\r').ToString(), query)));
            }
            else
            {
                hit = hit with { HasMore = true };
            }

            hits[key] = hit;
        }

        return ([.. hits.Values], result.IsCut);
    }

    private static string Escape(string query) => string.Concat(query.Select(c => @"\.*[^$".Contains(c) ? $"\\{c}" : c.ToString()));

    /// <summary>The part of a long line that has the match.</summary>
    private static string Shorten(string line, string query)
    {
        if (line.Length <= MaxLineLength)
        {
            return line;
        }

        var at = line.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        var start = at + query.Length <= MaxLineLength ? 0 : at - LengthBefore;
        start += start > 0 && char.IsLowSurrogate(line[start]) ? 1 : 0;
        var end = Math.Min(start + MaxLineLength, line.Length);
        end -= char.IsHighSurrogate(line[end - 1]) ? 1 : 0;
        return $"{(start > 0 ? "…" : "")}{line[start..end]}{(end < line.Length ? "…" : "")}";
    }

    private static void ThrowIfFailed(GitResult result, string command, int highest)
    {
        if (!result.IsCut && result.ExitCode > highest)
        {
            throw new InvalidOperationException($"git {command} failed: {result.Error.Trim()}");
        }
    }
}
