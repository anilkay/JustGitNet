namespace JustGitNet.Git;

/// <summary>IsTaken tells that the other branch has the same change in a commit of its own, usually from a cherry-pick.</summary>
public sealed record MissingCommit(CommitInfo Info, bool IsTaken);

/// <summary>Commits of one branch that another lacks. HasMore tells that there are older ones that are not in the list.</summary>
public sealed record MissingCommits(IReadOnlyList<MissingCommit> Items, bool HasMore);

/// <summary>What taking a single commit into a branch would do. With conflicts, Diff has both sides between git's conflict markers.</summary>
public sealed record PickPreview(IReadOnlyList<MergeConflict> Conflicts, CommitDiff Diff);
