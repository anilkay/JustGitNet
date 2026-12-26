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

    /// <summary>
    /// Puts what git has written here into the repository. Each file gets its name when it is complete, as git does it itself. Not for packs, which
    /// the commands for a single commit do not write.
    /// </summary>
    public void Keep(string repoPath)
    {
        foreach (var folder in Directory.EnumerateDirectories(Folder).Where(path => Path.GetFileName(path).Length == 2))
        {
            var goal = Directory.CreateDirectory(Path.Combine(repoPath, "objects", Path.GetFileName(folder))).FullName;
            foreach (var file in Directory.EnumerateFiles(folder).Where(path => !Path.GetFileName(path).StartsWith("tmp_", StringComparison.Ordinal)))
            {
                var target = Path.Combine(goal, Path.GetFileName(file));
                if (File.Exists(target))
                {
                    continue;
                }

                var part = Path.Combine(goal, $"tmp_obj_{Guid.NewGuid():N}");
                File.Copy(file, part);
                try
                {
                    File.Move(part, target);
                }
                catch (IOException) when (File.Exists(target))
                {
                    // Somebody else has just written the same.
                    File.SetAttributes(part, FileAttributes.Normal);
                    File.Delete(part);
                }
            }
        }
    }

    public async ValueTask DisposeAsync() => await GitFolder.DeleteAsync(Folder, _logger);
}
