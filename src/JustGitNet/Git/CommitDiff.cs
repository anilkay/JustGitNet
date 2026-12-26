using System.Globalization;
using System.Text;

namespace JustGitNet.Git;

public enum FileChange
{
    Modified,
    Added,
    Deleted,
    Renamed,
}

public enum DiffLineKind
{
    Context,
    Added,
    Removed,

    /// <summary>Not a line of the file: where the next lines are, or that the last line has no end.</summary>
    Note,
}

/// <summary>Old and New are the line's numbers before and after the change.</summary>
public sealed record DiffLine(DiffLineKind Kind, int? Old, int? New, string Text);

/// <summary>IsCut tells that Lines has only the beginning; Added and Removed count all that git printed.</summary>
public sealed record FileDiff(
    string Path, string? OldPath, FileChange Change, bool IsBinary, int Added, int Removed, IReadOnlyList<DiffLine> Lines, bool IsCut);

/// <summary>What a commit changed, or a merge would change. The totals cover every file; IsCut tells that some are missing from Files.</summary>
public sealed record CommitDiff(int FileCount, long Added, long Removed, IReadOnlyList<FileDiff> Files, bool IsCut)
{
    // A page with more than this is of no use to anyone and slow to open.
    public const int MaxFiles = 300;
    public const int MaxLines = 5000;
    public const int MaxFileLines = 1000;

    public static readonly CommitDiff None = new(0, 0, 0, [], IsCut: false);

    /// <summary>
    /// Reads what "git diff-tree --numstat -p" prints: a line with counts for each file, then the changes.
    /// When the output is incomplete its last line is ignored.
    /// </summary>
    public static CommitDiff Parse(string output, bool isIncomplete)
    {
        var lines = output.Split('\n');
        var end = lines.Length - 1; // After the last line break there is nothing, or a part of a line.
        var at = 0;
        int fileCount = 0;
        long added = 0, removed = 0;
        for (; at < end && !IsFileStart(lines[at]); at++)
        {
            var counts = lines[at].Split('\t');
            if (counts.Length >= 3)
            {
                // Binary files have "-" for both.
                fileCount++;
                added += ParseCount(counts[0]);
                removed += ParseCount(counts[1]);
            }
        }

        var files = new List<FileDiff>();
        var room = MaxLines;
        while (at < end && files.Count < MaxFiles && room > 0)
        {
            var file = ParseFile(lines, ref at, end, Math.Min(room, MaxFileLines));
            files.Add(file);
            room -= file.Lines.Count;
        }

        return new CommitDiff(fileCount, added, removed, files, isIncomplete || files.Count < fileCount);
    }

    private static bool IsFileStart(string line) => line.StartsWith("diff --git ", StringComparison.Ordinal);

    private static FileDiff ParseFile(string[] lines, ref int at, int end, int maxLines)
    {
        var path = PathFromStart(lines[at++]);
        string? oldPath = null;
        var change = FileChange.Modified;
        var isBinary = false;
        for (; at < end && !IsFileStart(lines[at]) && !lines[at].StartsWith("@@ ", StringComparison.Ordinal); at++)
        {
            var line = lines[at];
            if (line.StartsWith("new file ", StringComparison.Ordinal))
            {
                change = FileChange.Added;
            }
            else if (line.StartsWith("deleted file ", StringComparison.Ordinal))
            {
                change = FileChange.Deleted;
            }
            else if (line.StartsWith("rename from ", StringComparison.Ordinal))
            {
                change = FileChange.Renamed;
                oldPath = Unquote(line["rename from ".Length..]);
            }
            else if (line.StartsWith("rename to ", StringComparison.Ordinal))
            {
                path = Unquote(line["rename to ".Length..]);
            }
            else if (line.StartsWith("Binary files ", StringComparison.Ordinal))
            {
                isBinary = true;
            }
        }

        var shown = new List<DiffLine>();
        int added = 0, removed = 0;
        var isCut = false;
        void Show(DiffLineKind kind, int? before, int? after, string text)
        {
            if (shown.Count < maxLines)
            {
                shown.Add(new DiffLine(kind, before, after, text));
            }
            else
            {
                isCut = true;
            }
        }

        while (at < end && lines[at].StartsWith("@@ ", StringComparison.Ordinal))
        {
            var (before, beforeCount, after, afterCount) = ParseRange(lines[at]);
            Show(DiffLineKind.Note, null, null, lines[at++]);

            // Only the counts tell where the content ends: a line of a file can look like anything.
            var (beforeEnd, afterEnd) = (before + beforeCount, after + afterCount);
            while (at < end && (before < beforeEnd || after < afterEnd || lines[at].StartsWith('\\')))
            {
                var line = lines[at++];
                var text = line.Length > 0 ? line[1..].TrimEnd('\r') : "";
                switch (line.Length > 0 ? line[0] : ' ')
                {
                    case '+':
                        added++;
                        Show(DiffLineKind.Added, null, after++, text);
                        break;
                    case '-':
                        removed++;
                        Show(DiffLineKind.Removed, before++, null, text);
                        break;
                    case '\\':
                        Show(DiffLineKind.Note, null, null, "Dosyanın sonunda satır sonu yok");
                        break;
                    default:
                        Show(DiffLineKind.Context, before++, after++, text);
                        break;
                }
            }
        }

        // Nothing else is expected here, but going on from a line that is not a file's start would never end.
        while (at < end && !IsFileStart(lines[at]))
        {
            at++;
        }

        return new FileDiff(path, oldPath, change, isBinary, added, removed, shown, isCut || at >= end && lines[end].Length > 0);
    }

    /// <summary>"diff --git a/name b/name": the same name twice, unless later lines tell of a new one.</summary>
    private static string PathFromStart(string line)
    {
        var names = line["diff --git ".Length..];
        var first = Unquote(names[..(names.Length / 2)]);
        return first.Length > 2 ? first[2..] : first;
    }

    /// <summary>Git puts names with unusual characters in quotes, and writes those as in C: \t, \", or \303 for a byte.</summary>
    private static string Unquote(string name)
    {
        if (name.Length < 2 || name[0] != '"' || name[^1] != '"')
        {
            return name;
        }

        var bytes = new List<byte>();
        for (var i = 1; i < name.Length - 1;)
        {
            if (name[i] != '\\')
            {
                var end = name.IndexOf('\\', i) is var next and > 0 ? next : name.Length - 1;
                bytes.AddRange(Encoding.UTF8.GetBytes(name[i..end]));
                i = end;
                continue;
            }

            if (i + 3 < name.Length && name.AsSpan(i + 1, 3) is var digits && !digits.ContainsAnyExceptInRange('0', '7'))
            {
                bytes.Add((byte)Convert.ToInt32(digits.ToString(), 8));
                i += 4;
                continue;
            }

            bytes.Add((byte)(name[i + 1] switch { 'a' => '\a', 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', 'v' => '\v', var other => other }));
            i += 2;
        }

        return Encoding.UTF8.GetString([.. bytes]);
    }

    /// <summary>"@@ -5,2 +7 @@": two lines from line 5 became one line at line 7.</summary>
    private static (int Before, int BeforeCount, int After, int AfterCount) ParseRange(string line)
    {
        var parts = line.Split(' ', 4);
        var (before, beforeCount) = ParsePart(parts[1]);
        var (after, afterCount) = ParsePart(parts[2]);
        return (before, beforeCount, after, afterCount);
    }

    private static (int Start, int Count) ParsePart(string part)
    {
        var numbers = part[1..].Split(',');
        return (ParseCount(numbers[0]), numbers.Length > 1 ? ParseCount(numbers[1]) : 1);
    }

    private static int ParseCount(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
}
