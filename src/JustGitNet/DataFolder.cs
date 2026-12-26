namespace JustGitNet;

/// <summary>The folder with everything in it: the keys of the sessions, the hashes of the passwords and every repository.</summary>
public static class DataFolder
{
    private const UnixFileMode Mine = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode Others = UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <summary>
    /// Makes it if it is not there, and closes it to other users of the machine. Nobody gets past it then, whatever the rights of the files in it are.
    /// What an admin has opened to a group only is left like that. False if it stays open, because it belongs to somebody else.
    /// </summary>
    public static bool Prepare(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return true;
        }

        if ((Directory.CreateDirectory(path, Mine).UnixFileMode & Others) == 0)
        {
            return true;
        }

        try
        {
            File.SetUnixFileMode(path, Mine);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
