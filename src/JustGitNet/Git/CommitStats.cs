using System.Globalization;

namespace JustGitNet.Git;

/// <summary>Shared counts the commits of others that name this one as a co-author. Weeks counts both, in the weeks of the whole.</summary>
public sealed record Contributor(string Name, int Commits, int Shared, IReadOnlyList<int> Weeks)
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
        var people = new Dictionary<string, (int Commits, int Shared, int[] Weeks)>(StringComparer.OrdinalIgnoreCase);
        var firstMonday = FirstMonday(now);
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
            var week = WeekOf(time, firstMonday);
            Count(name, isShared: false);
            foreach (var other in CoAuthors.Parse(others, name))
            {
                Count(other, isShared: true);
            }

            if (week is { } index)
            {
                weeks[index]++;
            }

            void Count(string person, bool isShared)
            {
                var known = people.TryGetValue(person, out var found) ? found : (Commits: 0, Shared: 0, Weeks: new int[WeekCount]);
                people[person] = isShared ? known with { Shared = known.Shared + 1 } : known with { Commits = known.Commits + 1 };
                if (week is { } at)
                {
                    known.Weeks[at]++;
                }
            }

            if (moment is [>= '1' and <= '7' and var day, ' ', .. var hour] && int.TryParse(hour, NumberStyles.None, CultureInfo.InvariantCulture, out var at) && at < 24)
            {
                hours[day - '1'][at]++;
            }
        }

        return new CommitStats(
            commits, commits == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(first),
            [.. people.Select(p => new Contributor(p.Key, p.Value.Commits, p.Value.Shared, p.Value.Weeks)).OrderByDescending(p => p.Total).ThenBy(p => p.Name, StringComparer.Ordinal)],
            [.. weeks.Select((count, index) => (firstMonday.AddDays(7 * index), count))], hours, isCut);
    }

    /// <summary>The week a time is in, counted from 0; null if it is in none of them.</summary>
    internal static int? WeekOf(long unixSeconds, DateOnly firstMonday)
    {
        var start = new DateTimeOffset(firstMonday, TimeOnly.MinValue, TimeSpan.Zero).ToUnixTimeSeconds();
        return unixSeconds >= start && (unixSeconds - start) / (7 * 86400) is < WeekCount and var week ? (int)week : null;
    }

    internal static DateOnly FirstMonday(DateTimeOffset now) => MondayOf(DateOnly.FromDateTime(now.UtcDateTime)).AddDays(-7 * (WeekCount - 1));

    private static DateOnly MondayOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
}
