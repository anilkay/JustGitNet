using System.Globalization;
using JustGitNet.Data;
using JustGitNet.Git;

namespace JustGitNet.Repos;

/// <summary>What was said about one line: the first comment, then the answers to it.</summary>
public sealed record LineThread(PullEvent Root, IReadOnlyList<PullEvent> Answers);

/// <summary>A place in a change: the file, counted from 0, and the place in its lines.</summary>
public readonly record struct LinePlace(int File, int Index);

/// <summary>Where the comments on single lines stand in a change, and which form is open there.</summary>
public sealed class LineTalk
{
    /// <summary>So many lines are kept with a comment, the last of them being its own.</summary>
    public const int QuoteLines = 4;

    private const int MaxQuotedLength = 500;

    private readonly ILookup<LinePlace, LineThread> _threads;

    private LineTalk(IReadOnlyList<(LinePlace? Place, LineThread Thread)> all)
    {
        Threads = [.. all.Select(item => item.Thread)];
        Placed = all.Where(item => item.Place is not null).Select(item => item.Thread.Root.Id).ToHashSet();
        _threads = all.Where(item => item.Place is not null).ToLookup(item => item.Place!.Value, item => item.Thread);
    }

    public IReadOnlyList<LineThread> Threads { get; }

    /// <summary>The ids of the first comments whose line is still in the change.</summary>
    public IReadOnlySet<int> Placed { get; }

    public IEnumerable<LineThread> At(int file, int index) => _threads[new LinePlace(file, index)];

    public static LineTalk Of(PullRequest pull, IReadOnlyList<FileDiff> files)
    {
        var answers = pull.Events.Where(e => e.ReplyToId is not null).ToLookup(e => e.ReplyToId);
        return new LineTalk(pull.Events.Where(e => e.Path is not null).Select(root => (Find(root), new LineThread(root, [.. answers[root.Id]]))).ToList());

        LinePlace? Find(PullEvent root)
        {
            for (var file = 0; file < files.Count; file++)
            {
                if (files[file].Path == root.Path)
                {
                    return FindAgain(files[file], root) is { } index ? new LinePlace(file, index) : null;
                }
            }

            return null;
        }
    }

    /// <summary>The line with this number, before or after the change.</summary>
    public static int? FindLine(FileDiff file, bool isOld, int number)
    {
        for (var i = 0; i < file.Lines.Count; i++)
        {
            if (NumberOf(file.Lines[i], isOld) == number)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>
    /// The line a comment is about, in a change that may have moved it. It is the same line only if its text is, and if its text
    /// tells little, something before it has to be the same as well, or its number if nothing was before it.
    /// </summary>
    public static int? FindAgain(FileDiff file, PullEvent root)
    {
        var quoted = ReadQuote(root.Quote).Where(line => IsOn(line.Kind, root.IsOld)).Select(line => line.Text).Reverse().ToList();
        if (quoted.Count == 0)
        {
            return null;
        }

        var side = new List<(int Index, string Text)>();
        (int Same, int Distance, int Index)? best = null;
        for (var i = 0; i < file.Lines.Count; i++)
        {
            var line = file.Lines[i];
            if (line.Kind == DiffLineKind.Note)
            {
                side.Clear(); // What stands before a gap is not before this line.
                continue;
            }

            if (NumberOf(line, root.IsOld) is not { } number)
            {
                continue;
            }

            side.Add((i, Shorten(line.Text)));
            var same = 0;
            while (same < quoted.Count && same < side.Count && side[^(same + 1)].Text == quoted[same])
            {
                same++;
            }

            var distance = Math.Abs(number - (root.Line ?? 0));
            if (same > 0 && (best is null || same > best.Value.Same || same == best.Value.Same && distance < best.Value.Distance))
            {
                best = (same, distance, i);
            }
        }

        return best is { } found && (found.Same > 1 || quoted.Count == 1 && found.Distance == 0 || quoted[0].Count(char.IsLetterOrDigit) >= 4) ? found.Index : null;
    }

    /// <summary>
    /// The number in a branch's own file of a line that the change shows with this number, and all after it. A merge shows other
    /// numbers if the target has changed the file as well. Null if the lines are not all there, or it cannot be told where.
    /// </summary>
    public static int? FindIn(IReadOnlyList<string> source, FileDiff file, int first, int count)
    {
        var shown = file.Lines.Where(line => line.New is not null).ToDictionary(line => line.New!.Value, line => line.Text);
        var wanted = Enumerable.Range(first, count).Select(number => shown.GetValueOrDefault(number)).ToList();
        if (wanted.Contains(null))
        {
            return null;
        }

        if (shown.All(line => line.Key <= source.Count && source[line.Key - 1] == line.Value))
        {
            return first;
        }

        var places = Enumerable.Range(0, Math.Max(0, source.Count - count + 1)).Where(at => wanted.Index().All(line => source[at + line.Index] == line.Item)).Take(2).ToList();
        return places.Count == 1 ? places[0] + 1 : null;
    }

    /// <summary>What a comment proposes, as a change: the lines as they were, then the others.</summary>
    public static IReadOnlyList<DiffLine> ReadFix(PullEvent root) =>
    [
        .. ReadQuote(root.Quote).Where(line => line.Kind != DiffLineKind.Removed).TakeLast(root.FixLines).Select(line => line with { Kind = DiffLineKind.Removed }),
        .. (root.Fix ?? "").Split('\n').SkipLast(1).Select(text => new DiffLine(DiffLineKind.Added, null, null, text)),
    ];

    /// <summary>The line and what stands before it, each with a sign in front, as in a patch.</summary>
    /// <param name="from">A line that must be in it, with all after it.</param>
    public static string Quote(FileDiff file, int index, int? from = null)
    {
        var start = from ?? index;
        while (start > 0 && index - start + 1 < QuoteLines && file.Lines[start - 1].Kind != DiffLineKind.Note)
        {
            start--;
        }

        return string.Join('\n', file.Lines.Skip(start).Take(index - start + 1).Select(line =>
            $"{line.Kind switch { DiffLineKind.Added => '+', DiffLineKind.Removed => '-', _ => ' ' }}{Shorten(line.Text)}"));
    }

    public static IReadOnlyList<DiffLine> ReadQuote(string quote) =>
        [.. quote.Split('\n').Where(line => line.Length > 0)
            .Select(line => new DiffLine(line[0] switch { '+' => DiffLineKind.Added, '-' => DiffLineKind.Removed, _ => DiffLineKind.Context }, null, null, line[1..]))];

    /// <summary>For an address: the file, counted from 1, the side and the number of the line.</summary>
    public static string Address(int file, DiffLine line) =>
        string.Create(CultureInfo.InvariantCulture, $"{file + 1}-{(line.New is null ? 'o' : 'n')}{line.New ?? line.Old}");

    public static LinePlace? FindAddress(IReadOnlyList<FileDiff> files, string? address)
    {
        if (address?.Split('-') is not [var file, [var side and ('n' or 'o'), .. var line]]
            || !int.TryParse(file, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1 || number > files.Count
            || !int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out var wanted))
        {
            return null;
        }

        return FindLine(files[number - 1], isOld: side == 'o', wanted) is { } index ? new LinePlace(number - 1, index) : null;
    }

    private static int? NumberOf(DiffLine line, bool isOld) => isOld ? line.Old : line.New;

    private static bool IsOn(DiffLineKind kind, bool isOld) => kind == DiffLineKind.Context || kind == (isOld ? DiffLineKind.Removed : DiffLineKind.Added);

    private static string Shorten(string text) =>
        text.Length <= MaxQuotedLength ? text : text[..(char.IsHighSurrogate(text[MaxQuotedLength - 1]) ? MaxQuotedLength - 1 : MaxQuotedLength)];
}
