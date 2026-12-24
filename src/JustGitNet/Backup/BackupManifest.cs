using System.Text.Json;
using System.Text.Json.Serialization;

namespace JustGitNet.Backup;

/// <summary>What a backup holds. It is written last, so a backup without it was cut off.</summary>
public sealed record BackupManifest(int Format, DateTimeOffset CreatedAt, IReadOnlyList<BackupRepo> Repositories)
{
    public const string FileName = "manifest.json";

    /// <summary>Goes up when an older version could no longer read a backup.</summary>
    public const int CurrentFormat = 1;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}

public enum BackupState
{
    Saved,

    /// <summary>Nothing has been pushed yet. git cannot make a bundle of that.</summary>
    Empty,

    /// <summary>git could not read it. The backup has everything else.</summary>
    Failed,
}

/// <summary>Head is the full name of the default branch.</summary>
public sealed record BackupRepo(int Id, string Name, string Head, int RefCount, BackupState State);

/// <summary>The backup cannot be made or used. The message is for the person who runs the command.</summary>
public sealed class BackupException(string message, Exception? inner = null) : Exception(message, inner);
