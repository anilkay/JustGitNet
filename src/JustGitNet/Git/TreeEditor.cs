using System.Text;

namespace JustGitNet.Git;

/// <summary>Reads text files of a commit byte by byte, and writes trees in which some of them have another content.</summary>
/// <remarks>With an object folder, git writes there and not into the repository.</remarks>
public sealed class TreeEditor(GitRunner git)
{
    public const int MaxLength = 1024 * 1024;

    // One character for each byte, so that whatever encoding a file has comes out as it went in.
    public static Encoding Bytes => Encoding.Latin1;

    /// <summary>The bytes that a text of the page stands for.</summary>
    public static string FromText(string text) => Bytes.GetString(Encoding.UTF8.GetBytes(text));

    public static string ToText(string bytes) => Encoding.UTF8.GetString(Bytes.GetBytes(bytes));

    /// <summary>Each with its line break.</summary>
    public static List<string> Split(string text)
    {
        var lines = new List<string>();
        for (var start = 0; start < text.Length;)
        {
            var end = text.IndexOf('\n', start) is var found and >= 0 ? found + 1 : text.Length;
            lines.Add(text[start..end]);
            start = end;
        }

        return lines;
    }

    /// <summary>The mode and the id of an ordinary file; null for anything else. The commit or tree must be an id taken from git.</summary>
    public async Task<(string Mode, string Id)?> FindAsync(string repoPath, string commit, string path, CancellationToken ct, string? objectFolder = null)
    {
        var result = await git.RunAsync(["--git-dir", repoPath, "--literal-pathspecs", "ls-tree", "-z", commit, "--", path], ct, objectFolder: objectFolder);
        return result.ExitCode == 0 && result.Output.TrimEnd('\0').Split('\t', 2) is [var about, var name] && name == path
            && about.Split(' ') is [("100644" or "100755") and var mode, "blob", var id]
                ? (mode, id)
                : null;
    }

    private static Dictionary<string, string>? In(string? objectFolder) =>
        objectFolder is null ? null : new Dictionary<string, string> { ["GIT_OBJECT_DIRECTORY"] = objectFolder };

    /// <summary>One character for each byte; null if it is no text or too long.</summary>
    public async Task<string?> ReadAsync(string repoPath, string id, CancellationToken ct, string? objectFolder = null)
    {
        using var process = git.Start(["--git-dir", repoPath, "cat-file", "blob", id], environment: In(objectFolder));
        try
        {
            process.StandardInput.Close();
            var content = new MemoryStream();
            var buffer = new byte[64 * 1024];
            int count;
            while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer, ct)) > 0)
            {
                content.Write(buffer, 0, count);
                if (content.Length > MaxLength)
                {
                    return null;
                }
            }

            await process.WaitForExitAsync(ct);
            var text = Bytes.GetString(content.GetBuffer(), 0, (int)content.Length);
            return process.ExitCode != 0 ? throw new InvalidOperationException("git cat-file failed.") : text.Contains('\0') ? null : text;
        }
        finally
        {
            GitRunner.Kill(process);
        }
    }

    private async Task<string> WriteAsync(string repoPath, string text, string? objectFolder, CancellationToken ct)
    {
        using var process = git.Start(["--git-dir", repoPath, "hash-object", "-w", "--stdin"], environment: In(objectFolder));
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(Bytes.GetBytes(text), ct);
            process.StandardInput.Close();
            var id = (await process.StandardOutput.ReadToEndAsync(ct)).Trim();
            await process.WaitForExitAsync(ct);
            return process.ExitCode == 0 ? id : throw new InvalidOperationException("git hash-object failed.");
        }
        finally
        {
            GitRunner.Kill(process);
        }
    }

    /// <summary>The files of a commit or tree with another content for some of them. Returns the id of the new tree.</summary>
    public async Task<string> WriteTreeAsync(string repoPath, string commit, IReadOnlyList<(string Path, string Mode, string Bytes)> files, CancellationToken ct, string? objectFolder = null)
    {
        var entries = new StringBuilder();
        foreach (var (path, mode, bytes) in files)
        {
            entries.Append(mode).Append(' ').Append(await WriteAsync(repoPath, bytes, objectFolder, ct)).Append('\t').Append(path).Append('\0');
        }

        var folder = Directory.CreateTempSubdirectory("justgitnet-fix-").FullName;
        try
        {
            var index = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = Path.Combine(folder, "index") };
            Expect(await git.RunAsync(["--git-dir", repoPath, "read-tree", commit], ct, objectFolder: objectFolder, environment: index), "read-tree");
            Expect(await git.RunAsync(["--git-dir", repoPath, "update-index", "-z", "--index-info"], ct, objectFolder: objectFolder, input: entries.ToString(), environment: index), "update-index");
            return Expect(await git.RunAsync(["--git-dir", repoPath, "write-tree"], ct, objectFolder: objectFolder, environment: index), "write-tree");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    public static string Expect(GitResult result, string command) =>
        result.ExitCode == 0 ? result.Output.Trim() : throw new InvalidOperationException($"git {command} failed: {result.Error.Trim()}");
}
