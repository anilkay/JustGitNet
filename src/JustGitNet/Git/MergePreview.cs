namespace JustGitNet.Git;

public enum ConflictKind
{
    Content,
    Binary,
    DeletedAndChanged,
    Other,
}

public sealed record MergeConflict(string Path, ConflictKind Kind);

/// <summary>
/// What merging a branch into another would do. Ahead counts the commits it would bring, Behind those only the
/// other one has. With conflicts, Diff has both sides between git's conflict markers.
/// </summary>
public sealed record MergePreview(int Ahead, int Behind, bool IsRelated, IReadOnlyList<MergeConflict> Conflicts, CommitDiff Diff)
{
    /// <summary>
    /// Reads what "git merge-tree --write-tree -z --name-only --messages" prints: the id of the merged tree, the
    /// files in conflict, an empty field, then messages. A message is a number of paths, those paths, its type and
    /// its text.
    /// </summary>
    public static (string Tree, IReadOnlyList<MergeConflict> Conflicts) ParseMergeTree(string output)
    {
        var fields = output.Split('\0');
        var at = 1;
        var paths = new List<string>();
        for (; at < fields.Length && fields[at].Length > 0; at++)
        {
            paths.Add(fields[at]);
        }

        var kinds = new Dictionary<string, ConflictKind>();
        for (at++; at < fields.Length && int.TryParse(fields[at], out var count) && at + count + 2 < fields.Length; at += count + 3)
        {
            ConflictKind? kind = fields[at + count + 1] switch
            {
                "CONFLICT (contents)" => ConflictKind.Content,
                "CONFLICT (binary)" => ConflictKind.Binary,
                "CONFLICT (modify/delete)" => ConflictKind.DeletedAndChanged,
                _ => null,
            };
            foreach (var path in kind is null ? [] : fields[(at + 1)..(at + 1 + count)])
            {
                // A binary file is reported a second time as an ordinary conflict.
                if (kind != ConflictKind.Content || !kinds.ContainsKey(path))
                {
                    kinds[path] = kind!.Value;
                }
            }
        }

        return (fields[0], paths.Select(path => new MergeConflict(path, kinds.GetValueOrDefault(path, ConflictKind.Other))).ToList());
    }
}

/// <summary>What has changed about a branch that is to be merged since it was at an older commit.</summary>
/// <param name="Commits">Those that are new, the newest first.</param>
/// <param name="IsClean">Whether two merges are compared. With a conflict it is the branch itself.</param>
public sealed record PullProgress(string Tip, IReadOnlyList<CommitInfo> Commits, bool HasMore, CommitDiff Diff, bool IsClean);
