namespace JustGitNet.Git;

/// <summary>A commit and the commits it was made from; a merge has more than one.</summary>
public sealed record CommitLink(string Id, IReadOnlyList<string> Parents);

/// <summary>Half of a row's height: from the row's top edge to its middle (Above), or from there to its bottom edge.</summary>
public readonly record struct GraphLine(int From, int To, bool Above);

/// <summary>One commit in the drawing: the lane its dot is in and the lines that touch its row.</summary>
public sealed record GraphRow(int Lane, bool IsMerge, IReadOnlyList<GraphLine> Lines);

/// <summary>Lays out history as lanes side by side, so that branches and merges can be seen.</summary>
public static class CommitGraph
{
    /// <summary>History comes from anyone who may push, so the width is limited. Further branches get no line.</summary>
    public const int MaxLanes = 12;

    /// <summary>One row for each commit, newest first. Rows are made one by one, as they are asked for.</summary>
    public static IEnumerable<GraphRow> Draw(IEnumerable<CommitLink> history)
    {
        // The commit each lane is waiting for. Two lanes may wait for the same one: they meet at its dot.
        var lanes = new string?[MaxLanes];
        var seen = new HashSet<string>();
        foreach (var commit in history)
        {
            seen.Add(commit.Id);
            var lines = new List<GraphLine>();
            var lane = Array.IndexOf(lanes, commit.Id);
            if (lane < 0)
            {
                lane = Array.IndexOf(lanes, null);
            }

            // Without a free lane the dot is drawn over the last one, which stays with its own branch.
            var hasLane = lane >= 0;
            lane = hasLane ? lane : MaxLanes - 1;
            for (var i = 0; i < MaxLanes; i++)
            {
                if (lanes[i] == commit.Id)
                {
                    lines.Add(new GraphLine(i, lane, Above: true));
                    lanes[i] = null;
                }
                else if (lanes[i] is not null)
                {
                    lines.Add(new GraphLine(i, i, Above: true));
                    lines.Add(new GraphLine(i, i, Above: false));
                }
            }

            for (var i = 0; i < commit.Parents.Count; i++)
            {
                // A wrong clock can put a parent before its child. A line to it would never end.
                var parent = commit.Parents[i];
                if (seen.Contains(parent))
                {
                    continue;
                }

                // The first parent goes straight on, so that the main line stays where it is.
                var target = i == 0 ? (hasLane ? lane : -1) : Array.IndexOf(lanes, parent);
                if (target < 0 && i > 0)
                {
                    target = Array.IndexOf(lanes, null);
                }

                if (target >= 0)
                {
                    lanes[target] = parent;
                    lines.Add(new GraphLine(lane, target, Above: false));
                }
            }

            yield return new GraphRow(
                lane, commit.Parents.Count > 1, lines.Distinct().OrderBy(line => line.From).ThenBy(line => line.To).ToList());
        }
    }
}
