namespace JustGitNet.Git;

public enum EntryKind
{
    Folder,
    File,

    /// <summary>A symbolic link; its content is where it leads.</summary>
    Link,

    /// <summary>A commit of another repository. Its files are not here.</summary>
    Module,
}

/// <summary>Something in a folder, or the top folder itself, whose Path is empty.</summary>
public sealed record TreeEntry(string Path, EntryKind Kind, string Id, long Size)
{
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
}

public sealed record FolderContent(IReadOnlyList<TreeEntry> Items, bool IsCut);

/// <summary>The lines of a text file; IsCut tells that some are missing at the end. Binary files have none.</summary>
public sealed record FileContent(IReadOnlyList<string> Lines, bool IsBinary, bool IsCut);
