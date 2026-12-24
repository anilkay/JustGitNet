namespace JustGitNet.Git;

public static class GitFolder
{
    /// <summary>Deletes a folder git has written to. A failure is logged, not thrown.</summary>
    public static async Task DeleteAsync(string path, ILogger logger)
    {
        const int attempts = 3;
        for (var attempt = 1; Directory.Exists(path); attempt++)
        {
            try
            {
                // git marks its objects read-only, and Windows refuses to delete such files.
                foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    if (file.IsReadOnly)
                    {
                        file.IsReadOnly = false;
                    }
                }

                Directory.Delete(path, recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A git process that is still serving a clone may hold a file open.
                if (attempt == attempts)
                {
                    logger.LogError(error, "{Path} could not be deleted; remove it by hand", path);
                    return;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt));
            }
        }
    }
}
