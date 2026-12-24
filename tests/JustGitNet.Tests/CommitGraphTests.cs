using JustGitNet.Git;

namespace JustGitNet.Tests;

public class CommitGraphTests
{
    /// <summary>Each commit is "id" or "id: parent parent", newest first. A row reads "dot | lines from above | lines to below".</summary>
    private static string[] Draw(params string[] history) =>
        CommitGraph.Draw(history.Select(Parse)).Select(row =>
            $"{row.Lane}{(row.IsMerge ? "*" : "")} | {Lines(row, above: true)} | {Lines(row, above: false)}").ToArray();

    private static CommitLink Parse(string commit)
    {
        var parts = commit.Split(": ");
        return new CommitLink(parts[0], parts.Length > 1 ? parts[1].Split(' ') : []);
    }

    private static string Lines(GraphRow row, bool above) =>
        string.Join(' ', row.Lines.Where(line => line.Above == above).Select(line => $"{line.From}-{line.To}"));

    [Fact]
    public void Straight_history_is_one_line() =>
        Assert.Equal(["0 |  | 0-0", "0 | 0-0 | 0-0", "0 | 0-0 | "], Draw("c: b", "b: a", "a"));

    [Fact]
    public void Merged_branch_leaves_the_main_line_and_returns_to_it() =>
        Assert.Equal(
            ["0* |  | 0-0 0-1", "1 | 0-0 1-1 | 0-0 1-1", "0 | 0-0 1-1 | 0-0 1-1", "0 | 0-0 1-0 | "],
            Draw("m: c b", "b: a", "c: a", "a"));

    [Fact]
    public void Freed_lane_is_used_again() =>
        Assert.Equal(
            ["0* |  | 0-0 0-1", "1 | 0-0 1-1 | 0-0 1-1", "0* | 0-0 1-0 | 0-0 0-1", "1 | 0-0 1-1 | 0-0 1-1", "0 | 0-0 1-0 | "],
            Draw("m2: m1 x", "x: m1", "m1: a y", "y: a", "a"));

    [Fact]
    public void Merging_a_commit_that_is_already_expected_joins_its_line() =>
        Assert.Equal(
            ["0* |  | 0-0 0-1", "0* | 0-0 1-1 | 0-0 0-1 1-1", "1 | 0-0 1-1 | 0-0 1-1", "0 | 0-0 1-0 | "],
            Draw("m2: m1 x", "m1: a x", "x: a", "a"));

    [Fact]
    public void Merge_of_several_branches_draws_them_all() =>
        Assert.Equal("0* |  | 0-0 0-1 0-2", Draw("m: a b c", "a", "b", "c")[0]);

    [Fact]
    public void Parent_listed_before_its_child_by_a_wrong_clock_leaves_no_endless_line() =>
        Assert.Equal(
            ["0* |  | 0-0 0-1", "1 | 0-0 1-1 | 0-0", "0 | 0-0 | ", "0 |  | "],
            Draw("m: child a", "a", "child: a", "z"));

    [Fact]
    public void Number_of_lines_side_by_side_is_limited()
    {
        // Every commit merges twenty more branches that never end.
        var history = Enumerable.Range(0, 2000).Select(i =>
            new CommitLink($"c{i}", [$"c{i + 1}", .. Enumerable.Range(0, 20).Select(k => $"b{i}-{k}")]));
        var rows = CommitGraph.Draw(history).ToList();

        Assert.Equal(2000, rows.Count);
        Assert.All(rows, row => Assert.All(row.Lines, line => Assert.InRange(Math.Max(line.From, line.To), 0, CommitGraph.MaxLanes - 1)));
        Assert.All(rows, row => Assert.Equal(0, row.Lane));
    }

    [Fact]
    public void Commit_without_a_free_line_is_still_shown()
    {
        var parents = Enumerable.Range(0, 30).Select(i => $"b{i}").ToArray();
        var rows = CommitGraph.Draw([new CommitLink("m", parents), .. parents.Reverse().Select(id => new CommitLink(id, []))]).ToList();
        Assert.Equal(31, rows.Count);
        Assert.All(rows, row => Assert.InRange(row.Lane, 0, CommitGraph.MaxLanes - 1));
    }
}
