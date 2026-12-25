using System.Globalization;

namespace JustGitNet.Git;

/// <summary>Shared counts the commits of others that name this one as a co-author.</summary>
public sealed record Contributor(string Name, int Commits, int Shared, DateTimeOffset Last)
{
    public int Total => Commits + Shared;
}

/// <summary>
/// Who wrote the commits of a branch, and when. Weeks begin on Monday, and the last one is the current one. Hours has a row for
/// each day from Monday on, with the hours as they were where the author was. IsCut tells that older commits are left out.
/// </summary>
public sealed record CommitStats(
    int Commits, DateTimeOffset? First, IReadOnlyList<Contributor> People, IReadOnlyList<(DateOnly Monday, int Commits)> Weeks,
    IReadOnlyList<IReadOnlyList<int>> Hours, bool IsCut)
{
    public const int MaxCommits = 20_000;
    public const int WeekCount = 53;

    /// <summary>Reads lines of name, NUL, seconds since 1970, NUL, day of the week from 1 on, space, hour, NUL, co-authors.</summary>
    public static CommitStats Parse(string log, DateTimeOffset now, bool isCut)
    {
        var people = new Dictionary<string, (int Commits, int Shared, long Last)>(StringComparer.OrdinalIgnoreCase);
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var firstMonday = MondayOf(today).AddDays(-7 * (WeekCount - 1));
        var weeks = new int[WeekCount];
        var hours = Enumerable.Range(0, 7).Select(_ => new int[24]).ToArray();
        var first = long.MaxValue;
        var commits = 0;
        foreach (var line in log.Split('\n'))
        {
            // The clock of whoever wrote a commit may have been anywhere.
            if (line.Split('\0') is not [var name, var seconds, var moment, var others]
                || !long.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var time) || time > now.ToUnixTimeSeconds() + 86400)
            {
                continue;
            }

            commits++;
            first = Math.Min(first, time);
            var known = people.GetValueOrDefault(name);
            people[name] = known with { Commits = known.Commits + 1, Last = Math.Max(known.Last, time) };
            foreach (var other in CoAuthors.Parse(others, name))
            {
                known = people.GetValueOrDefault(other);
                people[other] = known with { Shared = known.Shared + 1, Last = Math.Max(known.Last, time) };
            }

            var week = (DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(time).UtcDateTime).DayNumber - firstMonday.DayNumber) / 7.0;
            if (week is >= 0 and < WeekCount)
            {
                weeks[(int)week]++;
            }

            if (moment is [>= '1' and <= '7' and var day, ' ', .. var hour] && int.TryParse(hour, NumberStyles.None, CultureInfo.InvariantCulture, out var at) && at < 24)
            {
                hours[day - '1'][at]++;
            }
        }

        return new CommitStats(
            commits, commits == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(first),
            [.. people.Select(p => new Contributor(p.Key, p.Value.Commits, p.Value.Shared, DateTimeOffset.FromUnixTimeSeconds(p.Value.Last))).OrderByDescending(p => p.Total).ThenBy(p => p.Name, StringComparer.Ordinal)],
            [.. weeks.Select((count, index) => (firstMonday.AddDays(7 * index), count))], hours, isCut);
    }

    private static DateOnly MondayOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
}
