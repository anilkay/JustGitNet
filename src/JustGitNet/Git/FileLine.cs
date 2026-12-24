namespace JustGitNet.Git;

/// <summary>
/// A file's history as a line: its stations are the commits that changed it, newest first, and each line of the file got on
/// at one of them. Current is the station whose file is shown.
/// </summary>
public sealed record FileLine(IReadOnlyList<CommitInfo> Stations, bool HasMore, int Current, IReadOnlyList<string?> Origins)
{
    /// <summary>As many stations as fit beside each other. The styles have a rule for each.</summary>
    public const int MaxStations = 20;

    private readonly Dictionary<string, int> _places = Stations.Index().ToDictionary(s => s.Item.Id, s => s.Index);

    /// <summary>The station where a line, counted from 0, got on; null if it lies before the ones shown.</summary>
    public int? StationOf(int line) => Origins.ElementAtOrDefault(line) is { } id && _places.TryGetValue(id, out var place) ? place : null;

    /// <summary>How many of the file's lines got on at the current station.</summary>
    public int NewLines => Origins.Count(id => id == Stations[Current].Id);
}
