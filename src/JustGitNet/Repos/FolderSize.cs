namespace JustGitNet.Repos;

public static class FolderSize
{
    private static readonly EnumerationOptions Everything = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    /// <summary>The size of all files below a folder; zero if it does not exist. Files that disappear meanwhile are left out.</summary>
    public static long Of(string path)
    {
        long size = 0;
        try
        {
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", Everything))
            {
                try
                {
                    size += file.Length;
                }
                catch (IOException)
                {
                    // git renames and deletes its files at any time.
                }
            }
        }
        catch (IOException)
        {
            // The folder itself is gone.
        }

        return size;
    }
}
