using System.Globalization;

namespace JustGitNet.Git;

/// <summary>How many lines the commits of each week added and removed, in the weeks that <see cref="CommitStats"/> has.</summary>
public sealed record LineStats(IReadOnlyList<(DateOnly Monday, long Added, long Removed)> Weeks)
{
    /// <summary>So many weeks may reach beyond the scale of a drawing.</summary>
    public const int MaxBeyond = 2;

    public long Added => Weeks.Sum(week => week.Added);

    public long Removed => Weeks.Sum(week => week.Removed);

    /// <summary>
    /// The largest number a drawing has to have room for. Somebody adds the code of a whole other project once, and next to that
    /// nothing else could be seen; such a week is left to be cut off.
    /// </summary>
    public long Scale
    {
        get
        {
            var sizes = Weeks.Select(week => Math.Max(week.Added, week.Removed)).Where(size => size > 0).OrderDescending().ToList();
            return sizes.Count == 0 ? 0 : sizes.Count > MaxBeyond && sizes[0] > 4 * sizes[MaxBeyond] ? 2 * sizes[MaxBeyond] : sizes[0];
        }
    }

    /// <summary>Reads a line of NUL and seconds since 1970 for each commit, each followed by git's lines of added, tab, removed, tab, path.</summary>
    public static LineStats Parse(string log, DateTimeOffset now)
    {
        var first = CommitStats.FirstMonday(now);
        var weeks = new (long Added, long Removed)[CommitStats.WeekCount];
        int? week = null;
        foreach (var line in log.Split('\n'))
        {
            if (line is ['\0', .. var seconds])
            {
                week = long.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var time) ? CommitStats.WeekOf(time, first) : null;
            }
            else if (week is { } index && line.Split('\t', 3) is [var added, var removed, var path] && !FileReader.IsForeign(path)
                && long.TryParse(added, NumberStyles.None, CultureInfo.InvariantCulture, out var more)
                && long.TryParse(removed, NumberStyles.None, CultureInfo.InvariantCulture, out var less))
            {
                weeks[index] = (weeks[index].Added + more, weeks[index].Removed + less);
            }
        }

        return new LineStats([.. weeks.Select((sum, index) => (first.AddDays(7 * index), sum.Added, sum.Removed))]);
    }
}
