using JustGitNet.Access;
using JustGitNet.Code;
using JustGitNet.Git;
using JustGitNet.Repos;
using JustGitNet.Web;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class FilesModel(
    AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, FileReader files, ILogger<FilesModel> logger)
    : PathPageModel(access, repos, reader, options, files)
{
    // Longer texts are shown as they were typed.
    private const int MaxMarkdownLength = 256 * 1024;

    // Finding a file's past can mean reading all of a long history. The file itself does not wait for that.
    private static readonly TimeSpan HistoryTime = TimeSpan.FromSeconds(4);

    /// <summary>What is in the folder, if the path leads to one.</summary>
    public FolderContent? Folder { get; private set; }

    /// <summary>The file at the path, or the folder's README.</summary>
    public TreeEntry? Shown { get; private set; }

    public FileContent? Text { get; private set; }

    /// <summary>The file as a formatted text, if it is one and its source was not asked for.</summary>
    public string? Html { get; private set; }

    /// <summary>The language the file is written in, if it is a known one.</summary>
    public Language? Language { get; private set; }

    /// <summary>The file's lines as coloured HTML, if there are colours for it.</summary>
    public IReadOnlyList<string>? Coloured { get; private set; }

    public bool IsMarkdown => Shown is not null && IsMarkdownName(Shown.Name);

    /// <summary>Whether to offer a form with the file's text: only for what is on a branch now.</summary>
    public bool CanEdit => EditService.CanEdit(Access) && Commit is null && Shown is { Kind: EntryKind.File, Size: <= TreeEditor.MaxLength } && Text is { IsBinary: false };

    /// <summary>The file's history, unless it took too long to find.</summary>
    public FileLine? Line { get; private set; }

    public async Task<IActionResult> OnGetAsync(
        string owner, string repo, string? path, string? branch, string? commit, bool source, CancellationToken ct)
    {
        if (!await FindAsync(owner, repo, path, branch, commit, ct))
        {
            return NotFound();
        }

        if (Entry is null)
        {
            // Choosing another branch often leads here. The page says so and still offers the way back.
            Response.StatusCode = FilePath.Length == 0 ? StatusCodes.Status200OK : StatusCodes.Status404NotFound;
            return Page();
        }

        if (Entry.Kind == EntryKind.Folder)
        {
            Folder = await Files.ListAsync(DiskPath, Entry, ct);
            Shown = FindReadme(Folder);
        }
        else if (Entry.Kind != EntryKind.Module)
        {
            Shown = Entry;
        }

        if (Shown is not null)
        {
            Text = await Files.ReadAsync(DiskPath, Shown, ct);
            if (IsMarkdown && !source && !Text.IsBinary && !Text.IsCut && Shown.Size <= MaxMarkdownLength)
            {
                Html = Markdown.ToHtml(string.Join('\n', Text.Lines), LinkFrom, PictureFrom);
            }

            // What a link holds is a path, whatever its own name is.
            Language = Text.IsBinary || Shown.Kind != EntryKind.File ? null : Language.Of(Shown.Name, Text.Lines.FirstOrDefault() ?? "");
            Coloured = Html is null && Language is not null ? Highlighter.ToHtml(Text.Lines, Language) : null;
        }

        if (Folder is null && Text is not null)
        {
            Line = await FindLineAsync(Text.Lines.Count, ct);
        }

        return Page();
    }

    /// <summary>The same file when it left a station.</summary>
    public string LinkToStation(CommitInfo station) => LinkTo(FilePath, "files", Branch, station.Id);

    /// <summary>The stations before those shown, on a line that ends at the oldest of them.</summary>
    public string LinkToOlder(FileLine line) => LinkTo(FilePath, "files", null, line.Stations[^1].Id);

    /// <summary>The same path now, not at a commit.</summary>
    public string LinkToNow() => LinkTo(FilePath, "files", Branch ?? Branches.FirstOrDefault(), null);

    private async Task<FileLine?> FindLineAsync(int lineCount, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(HistoryTime);
        try
        {
            var origins = Reader.FindOriginsAsync(DiskPath, Tip, FilePath, lineCount, limit.Token);
            var stations = ListStationsAsync(limit.Token);
            await Task.WhenAll(origins, stations);
            var (list, current) = await stations;
            return current < 0 ? null : new FileLine(list.Take(FileLine.MaxStations).ToList(), list.Count > FileLine.MaxStations, current, await origins);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogInformation("The history of a file in repository {Id} took too long to find.", Access.Repo.Id);
            return null;
        }
        catch (InvalidOperationException error)
        {
            logger.LogWarning(error, "The history of a file in repository {Id} could not be read.", Access.Repo.Id);
            return null;
        }
    }

    private async Task<(IReadOnlyList<CommitInfo> Stations, int Current)> ListStationsAsync(CancellationToken ct)
    {
        const int limit = FileLine.MaxStations + 1;
        var here = await Reader.ListChangesAsync(DiskPath, Tip, FilePath, limit, ct);
        if (Commit is null || Branch is null || here.Count == 0)
        {
            return (here, here.Count > 0 ? 0 : -1);
        }

        // The branch's line goes on after this commit. The file is as it was when it left the last station before it.
        var all = await Reader.ListChangesAsync(DiskPath, Branch.Tip, FilePath, limit, ct);
        var current = all.Take(FileLine.MaxStations).Select(station => station.Id).ToList().IndexOf(here[0].Id);
        return current >= 0 ? (all, current) : (here, 0);
    }

    private static TreeEntry? FindReadme(FolderContent folder)
    {
        string[] names = ["README.md", "README.markdown", "README", "README.txt"];
        return names.Select(name => folder.Items.FirstOrDefault(e => e.Kind == EntryKind.File && e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(entry => entry is not null);
    }

    private static bool IsMarkdownName(string name) =>
        name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase);

    // ---- Addresses in a formatted text ----

    private string? LinkFrom(string address) =>
        address.StartsWith('#') || IsWebAddress(address) || address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
            ? address
            : Resolve(address) is var (path, rest) ? LinkTo(path) + rest : null;

    private string? PictureFrom(string address) =>
        !IsWebAddress(address) && Resolve(address) is var (path, _) && Picture.TypeOf(path) is not null ? LinkTo(path, "raw") : null;

    private static bool IsWebAddress(string address) =>
        address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || address.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

    /// <summary>The path in the repository that an address in the shown file means, and the "#..." after it.</summary>
    private (string Path, string Hash)? Resolve(string address)
    {
        var end = address.IndexOfAny(['?', '#']) is var mark and >= 0 ? mark : address.Length;
        var hash = address.IndexOf('#');
        var target = Uri.UnescapeDataString(address[..end]);

        // "javascript:...", or "//example.com", which means another site.
        if (target.Length == 0 || target.Split('/')[0].Contains(':') || target.StartsWith("//", StringComparison.Ordinal))
        {
            return null;
        }

        var folder = target[0] == '/' || !Shown!.Path.Contains('/') ? "" : Shown.Path[..Shown.Path.LastIndexOf('/')];
        var parts = new List<string>();
        foreach (var part in $"{folder}/{target}".Split('/').Where(part => part is not ("" or ".")))
        {
            if (part != "..")
            {
                parts.Add(part);
            }
            else if (parts.Count > 0)
            {
                parts.RemoveAt(parts.Count - 1);
            }
            else
            {
                return null; // Above the repository there is nothing.
            }
        }

        return (string.Join('/', parts), hash >= 0 ? address[hash..] : "");
    }
}
