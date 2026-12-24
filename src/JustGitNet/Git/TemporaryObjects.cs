namespace JustGitNet.Git;

/// <summary>
/// A folder in the system's temporary folder where git writes new objects while it still finds those of a repository, which
/// is not written to. Dispose deletes it.
/// </summary>
public sealed class TemporaryObjects : IAsyncDisposable
{
    /// <summary>Start of the names of these folders.</summary>
    public const string Prefix = "justgitnet-merge-";

    private readonly ILogger _logger;

    private TemporaryObjects(string folder, ILogger logger) => (Folder, _logger) = (folder, logger);

    public string Folder { get; }

    public static async Task<TemporaryObjects> CreateAsync(string repoPath, ILogger logger, CancellationToken ct)
    {
        var objects = new TemporaryObjects(Directory.CreateTempSubdirectory(Prefix).FullName, logger);
        try
        {
            Directory.CreateDirectory(Path.Combine(objects.Folder, "info"));
            var original = Path.GetFullPath(Path.Combine(repoPath, "objects")).Replace('\\', '/');
            await File.WriteAllTextAsync(Path.Combine(objects.Folder, "info", "alternates"), original + "\n", ct);
            return objects;
        }
        catch
        {
            await objects.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync() => await GitFolder.DeleteAsync(Folder, _logger);
}
