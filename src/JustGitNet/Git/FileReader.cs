using System.Diagnostics;
using System.Globalization;
using JustGitNet.Code;

namespace JustGitNet.Git;

/// <summary>
/// Reads the files a commit has. Nothing is ever written to disk, so a name in a repository never becomes a path of this
/// machine.
/// </summary>
public sealed class FileReader(GitRunner git)
{
    /// <summary>More than this in one folder, or in one file, is of no use on a page.</summary>
    public const int MaxEntries = 1000;
    public const int MaxLines = 5000;
    public const int MaxPaths = 20_000;
    public const int MaxLength = 1024 * 1024;

    private const int MaxListLength = 4 * 1024 * 1024;

    // As far as git itself looks for a NUL to tell binary files from text.
    private const int BinaryCheckLength = 8000;

    /// <summary>
    /// What a commit has at a path, or null. The commit must be an id taken from git. The path may be any text; it is
    /// never read as an option or a pattern.
    /// </summary>
    public async Task<TreeEntry?> FindAsync(string repoPath, string commit, string path, CancellationToken ct = default)
    {
        if (path.Length == 0)
        {
            return new TreeEntry("", EntryKind.Folder, commit, 0);
        }

        // Git would take these for a place relative to its own folder.
        if (path.Split('/').Any(part => part is "" or "." or ".."))
        {
            return null;
        }

        var result = await git.RunAsync(["--git-dir", repoPath, "--literal-pathspecs", "ls-tree", "-z", "-l", commit, "--", path], ct);
        return result.ExitCode == 0
            ? result.Output.Split('\0').Where(line => line.Length > 0).Select(line => Parse(line, folder: "")).FirstOrDefault(e => e.Path == path)
            : null; // Such as a name this machine's git takes for one outside the repository.
    }

    /// <summary>What is in a folder: folders first, then everything else.</summary>
    public async Task<FolderContent> ListAsync(string repoPath, TreeEntry folder, CancellationToken ct = default)
    {
        var result = await git.RunAsync(["--git-dir", repoPath, "ls-tree", "-z", "-l", folder.Id, "--"], ct, cutAt: MaxListLength);
        ThrowIfFailed(result, "ls-tree");

        // After the last NUL there is nothing, or a part of an entry.
        var entries = result.Output.Split('\0').SkipLast(1).Select(line => Parse(line, folder.Path)).ToList();
        return new FolderContent(
            entries.OrderBy(entry => entry.Kind != EntryKind.Folder).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).Take(MaxEntries).ToList(),
            IsCut: result.IsCut || entries.Count > MaxEntries);
    }

    /// <summary>The paths of all files of a commit, for finding one by its name.</summary>
    public async Task<(IReadOnlyList<string> Paths, bool IsCut)> ListPathsAsync(string repoPath, string commit, CancellationToken ct = default)
    {
        var result = await git.RunAsync(["--git-dir", repoPath, "ls-tree", "-r", "-z", "--name-only", commit, "--"], ct, cutAt: MaxListLength);
        ThrowIfFailed(result, "ls-tree");
        var paths = result.Output.Split('\0').SkipLast(1).ToList();
        return (paths.Take(MaxPaths).ToList(), result.IsCut || paths.Count > MaxPaths);
    }

    /// <summary>How many bytes of each language a commit has, the most first. Prose and data count only if there is nothing else.</summary>
    public async Task<(IReadOnlyList<(string Name, long Size)> Languages, int FileCount)> MeasureAsync(string repoPath, string commit, CancellationToken ct = default)
    {
        var result = await git.RunAsync(["--git-dir", repoPath, "ls-tree", "-r", "-z", "-l", commit, "--"], ct, cutAt: 2 * MaxListLength);
        ThrowIfFailed(result, "ls-tree");
        var files = result.Output.Split('\0').SkipLast(1).Select(line => Parse(line, folder: "")).Where(entry => entry.Kind == EntryKind.File).ToList();
        var known = files.Where(file => !IsForeign(file.Path)).Select(file => (Language: Language.Of(file.Name, ""), file.Size)).Where(file => file.Language is not null).ToList();
        var code = known.Where(file => file.Language!.IsCode).ToList();
        return (
            (code.Count > 0 ? code : known).GroupBy(file => file.Language!.Name, (name, all) => (name, Size: all.Sum(file => file.Size)))
                .Where(language => language.Size > 0).OrderByDescending(language => language.Size).ThenBy(language => language.name, StringComparer.Ordinal).ToList(),
            files.Count);
    }

    /// <summary>Written by others or by a program, by the usual names for it.</summary>
    internal static bool IsForeign(string path) =>
        path.Split('/').SkipLast(1).Any(folder => folder is "node_modules" or "vendor" or "third_party" or "dist") || path.EndsWith(".min.js", StringComparison.Ordinal) || path.EndsWith(".min.css", StringComparison.Ordinal);

    public async Task<FileContent> ReadAsync(string repoPath, TreeEntry file, CancellationToken ct = default)
    {
        var result = await git.RunAsync(["--git-dir", repoPath, "cat-file", "blob", file.Id], ct, cutAt: MaxLength);
        ThrowIfFailed(result, "cat-file");
        var text = result.Output;
        if (text.AsSpan(0, Math.Min(text.Length, BinaryCheckLength)).Contains('\0'))
        {
            return new FileContent([], IsBinary: true, IsCut: false);
        }

        // The line break ends the last line; it does not begin another one.
        var lines = text.Split('\n').ToList();
        if (lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return new FileContent(
            lines.Take(MaxLines).Select(line => line.TrimEnd('\r')).ToList(), IsBinary: false, IsCut: result.IsCut || lines.Count > MaxLines);
    }

    /// <summary>
    /// Starts a git process that prints the file exactly as it is, however large. The caller must dispose the process, and
    /// kill it when giving up early.
    /// </summary>
    public Process Open(string repoPath, TreeEntry file)
    {
        var process = git.Start(["--git-dir", repoPath, "cat-file", "blob", file.Id]);
        process.StandardInput.Close();
        return process;
    }

    /// <summary>Starts a git process that prints all files of a commit as a zip file, in a folder with this name. As for Open.</summary>
    public Process OpenArchive(string repoPath, string commit, string folder)
    {
        var process = git.Start(["--git-dir", repoPath, "archive", "--format=zip", $"--prefix={folder}/", commit, "--"]);
        process.StandardInput.Close();
        return process;
    }

    /// <summary>"100644 blob {id}    123\tname"; what has no size has "-" for it.</summary>
    private static TreeEntry Parse(string line, string folder)
    {
        var tab = line.IndexOf('\t');
        var fields = line[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var kind = (fields[0], fields[1]) switch
        {
            (_, "tree") => EntryKind.Folder,
            (_, "commit") => EntryKind.Module,
            ("120000", _) => EntryKind.Link,
            _ => EntryKind.File,
        };
        _ = long.TryParse(fields[3], CultureInfo.InvariantCulture, out var size);
        var name = line[(tab + 1)..];
        return new TreeEntry(folder.Length == 0 ? name : $"{folder}/{name}", kind, fields[2], size);
    }

    private static void ThrowIfFailed(GitResult result, string command)
    {
        if (!result.IsCut && result.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {command} failed: {result.Error.Trim()}");
        }
    }
}
