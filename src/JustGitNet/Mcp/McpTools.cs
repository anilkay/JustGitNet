using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Code;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;

namespace JustGitNet.Mcp;

/// <summary>
/// What agents can ask, and how they say something about a pull request. Every answer comes from the same places as the pages.
/// Nothing here changes a file, a branch or what somebody else has said: that is left to people. The answers
/// are limited in length: an agent pays for each word, and can ask for the next part.
/// </summary>
public sealed class McpTools(AccessService access, RepoService repos, GitReader reader, FileReader files, CodeSearch search, PullService pulls, CheckService checks)
{
    /// <summary>About what clients accept in one answer.</summary>
    public const int MaxLength = 60_000;

    private const int MaxLineLength = 2000;

    // Of an argument that names something. Paths may be long; git itself has no use for more.
    private const int MaxNameLength = 4096;
    private const int DefaultLines = 500;
    private const int CommitsPerPage = 50;

    private sealed record Argument(string Name, string Description, bool IsNumber = false, bool IsRequired = false, bool CanBeEmpty = false);

    private sealed record Tool(string Name, string Title, string Description, Func<McpTools, Call, Task<string>> Run, params Argument[] Arguments)
    {
        /// <summary>What the token must allow. Whatever takes more than reading leaves something behind.</summary>
        public TokenRights Needs { get; init; }

        public bool IsWriting => Needs > TokenRights.Read;
    }

    /// <summary>Tells the agent what to do differently. It is an answer, not a failure of the server.</summary>
    private sealed class Refusal(string message) : Exception(message);

    private static readonly Argument Repository = new("repository", "\"owner/name\", as list_repositories prints it.", IsRequired: true);
    private static readonly Argument Ref = new("ref", "A branch name or a full 40-character commit id. The default branch if left out.");
    private static readonly Argument FilePath = new("path", "Path of the file from the top of the repository, such as src/app.cs.", IsRequired: true);
    private static readonly Argument StartLine = new("start_line", "First line, counted from 1. 1 if left out.", IsNumber: true);
    private static readonly Argument LineCount = new("line_count", "How many lines. 500 if left out.", IsNumber: true);

    private static readonly Argument PullNumber = new("number", "The pull request's number, as list_pull_requests prints it.", IsNumber: true, IsRequired: true);
    private static readonly Argument Commit = new("commit", "The \"last commit\" that read_pull_request printed. If there is a newer one by now, nothing is written, because the lines may have moved.", IsRequired: true);
    private static readonly Argument Words = new("text", "What to say, in Markdown. Write in the language of the pull request.", IsRequired: true);

    private static readonly Tool[] All =
    [
        new("list_repositories", "List repositories", "Lists the repositories this token may read, with your access and the time of the last push. Start here.",
            (tools, call) => tools.ListRepositoriesAsync(call)),
        new("read_guide", "Read how to work here", "Explains step by step how to review a pull request, how to do a task and open one, and how to answer a review. Read the part you need once, before you begin.",
            (_, call) => Task.FromResult(AgentGuide.Read(call.Text("topic")) ?? throw new Refusal($"topic must be one of {AgentGuide.TopicNames}, or left out for all.")),
            new Argument("topic", $"One of {AgentGuide.TopicNames}. Everything if left out.")),
        new("list_branches", "List branches", "Lists the branches of a repository with their last commit, the default branch first.",
            (tools, call) => tools.ListBranchesAsync(call), Repository),
        new("list_tags", "List tags", "Lists the tags of a repository, newest first, with the commit each marks and its message. Tags often mark releases. Use the commit id as ref.",
            (tools, call) => tools.ListTagsAsync(call), Repository),
        new("list_files", "List files", "Lists one folder of a repository: folders end with a slash, files have their size in bytes. It does not go into subfolders.",
            (tools, call) => tools.ListFilesAsync(call), Repository, new("path", "The folder. The top folder if left out."), Ref),
        new("read_file", "Read a file", "Reads a text file with line numbers. Long files come in parts.",
            (tools, call) => tools.ReadFileAsync(call), Repository, FilePath, Ref, StartLine, LineCount),
        new("search_code", "Search files", "Finds a text in the files of a repository and in their names. Upper and lower case are the same; it is no regular expression. "
            + "Prints up to 10 lines a file, with line numbers.",
            (tools, call) => tools.SearchCodeAsync(call), Repository,
            new("query", "The text to find, within one line. 2 to 200 characters.", IsRequired: true),
            new("branch", "A branch name, or * for all branches. The default branch if left out.")),
        new("list_commits", "List commits", "Lists commits, newest first: id, date, author and first line of the message. With a path, only those that changed that file or folder. With a query, only those whose message has that text.",
            (tools, call) => tools.ListCommitsAsync(call), Repository, Ref,
            new("path", "Only commits that changed this file or folder. The newest 50 are listed."),
            new("page", "Page of 50 commits, counted from 1. Not together with path or query.", IsNumber: true),
            new("query", "Only commits with this text in their message, or whose id begins with it. 2 to 200 characters. The newest 20 on a branch are listed; ref must then be a branch name or * for all branches.")),
        new("show_commit", "Show a commit", "Shows a commit's whole message, indented by four spaces, and what it changed. A merge is compared with its first parent.",
            (tools, call) => tools.ShowCommitAsync(call), Repository,
            new("commit", "Full 40-character id, or a branch name for its last commit.", IsRequired: true),
            new("path", "Show the changes of this file only.")),
        new("find_line_origins", "Find where lines came from", "Tells for the lines of a file which commit each came with, like git blame. Use show_commit on an id to see why.",
            (tools, call) => tools.FindLineOriginsAsync(call), Repository, FilePath, Ref, StartLine, LineCount),
        new("list_pull_requests", "List pull requests", "Lists the pull requests of a repository, newest first, with their branches and how they were reviewed.",
            (tools, call) => tools.ListPullRequestsAsync(call), Repository,
            new("state", "open, merged or closed. open if left out."),
            new("page", "Page of 30, counted from 1.", IsNumber: true)),
        new("read_pull_request", "Read a pull request", "Shows a pull request: its description, whether it can be merged, what was said about it, its commits and what it changes. What people wrote is indented by four spaces. "
            + "Each line of the changes begins with its number: the one after the change or, for a removed line (-), the one before it.",
            (tools, call) => tools.ReadPullRequestAsync(call), Repository, PullNumber,
            new("path", "Show the changes of this file only.")),
        new("open_pull_request", "Open a pull request", "Asks for the merge of one branch into another. Push the source first, with git and this same token as the password. "
            + $"A token for agents pushes only to branches that begin with {AccessToken.AgentBranches}, and opens pull requests only from there. A person reviews and merges it. Later pushes to the source appear in it by themselves.",
            (tools, call) => tools.OpenPullRequestAsync(call), Repository,
            new("source", "The branch with the changes.", IsRequired: true),
            new("title", "What it does, in one line. Write in the language of the repository.", IsRequired: true),
            new("description", "Why, and what to look at, in Markdown."),
            new("target", "The branch to merge into. The default branch if left out."),
            new("reviewers", "User names of who should review it, separated by commas.")) { Needs = TokenRights.Agent },
        new("comment_on_pull_request", "Comment on a pull request", "Writes a comment on a pull request as a whole, such as a summary of a review. Everybody who may read the repository sees it, "
            + "marked as written by an agent for this token's user. For single lines use comment_on_line or suggest_fix.",
            (tools, call) => tools.CommentAsync(call), Repository, PullNumber, Words) { Needs = TokenRights.Comment },
        new("comment_on_line", "Comment on a line", "Writes a comment on one line that an open pull request changes or shows. Read what was already said first, and do not repeat it.",
            (tools, call) => tools.CommentOnLineAsync(call), Repository, PullNumber, Commit, FilePath,
            new("line", "The line's number, as read_pull_request prints it.", IsNumber: true, IsRequired: true), Words,
            new("side", "new for lines that are there after the change, old for removed ones. new if left out.")) { Needs = TokenRights.Comment },
        new("suggest_fix", "Suggest a fix", "Proposes other lines for up to 50 lines of an open pull request, with an explanation. Nothing changes until a person who may push presses a button on the page; "
            + "that makes a commit. The lines must be there after the change and be shown by read_pull_request.",
            (tools, call) => tools.SuggestFixAsync(call), Repository, PullNumber, Commit, FilePath,
            new("line", "The number of the last line to replace, as read_pull_request prints it.", IsNumber: true, IsRequired: true),
            new("start_line", "The number of the first line to replace. The same as line if left out.", IsNumber: true),
            new("replacement", "The new lines exactly as they shall be in the file, with their indentation and without line numbers or +. Empty to delete the lines.", IsRequired: true, CanBeEmpty: true),
            new("text", "Why, in Markdown. Write in the language of the pull request.", IsRequired: true)) { Needs = TokenRights.Comment },
        new("answer_comment", "Answer a comment", "Answers a comment on a line of a pull request.",
            (tools, call) => tools.AnswerCommentAsync(call), Repository, PullNumber,
            new("comment", "The number in brackets that read_pull_request prints with the comment.", IsNumber: true, IsRequired: true), Words) { Needs = TokenRights.Comment },
    ];

    public static JsonArray Describe() => new([.. All.Select(tool => new JsonObject
    {
        ["name"] = tool.Name,
        ["title"] = tool.Title,
        ["description"] = tool.Description,
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(tool.Arguments.Select(a => KeyValuePair.Create<string, JsonNode?>(a.Name, a.IsNumber
                ? new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["description"] = a.Description }
                : new JsonObject { ["type"] = "string", ["description"] = a.Description }))),
            ["required"] = new JsonArray([.. tool.Arguments.Where(a => a.IsRequired).Select(a => JsonValue.Create(a.Name))]),
            ["additionalProperties"] = false,
        },
        ["annotations"] = new JsonObject { ["readOnlyHint"] = !tool.IsWriting, ["destructiveHint"] = false, ["idempotentHint"] = !tool.IsWriting, ["openWorldHint"] = false },
    })]);

    public async Task<(string Text, bool IsError)> CallAsync(TokenLogin login, string name, JsonElement arguments, CancellationToken ct)
    {
        var tool = All.FirstOrDefault(t => t.Name == name) ?? throw new McpException($"Unknown tool. There are: {string.Join(", ", All.Select(t => t.Name))}.");
        try
        {
            if (login.Rights < tool.Needs)
            {
                throw new Refusal(login.Rights == TokenRights.Read
                    ? "This token may only read. The user can create one for an agent on the account page."
                    : "This token may only read and comment. The user can create one with the right \"Agent\" on the account page.");
            }

            return (await tool.Run(this, new Call(login, ReadArguments(tool, arguments), ct)), IsError: false);
        }
        catch (Refusal refusal)
        {
            return (refusal.Message, IsError: true);
        }
    }

    // ---- Arguments ----

    private sealed record Call(TokenLogin Login, IReadOnlyDictionary<string, object> Arguments, CancellationToken Ct)
    {
        public string? Text(string name) => Arguments.GetValueOrDefault(name) as string;

        public int Number(string name, int ifMissing) => Arguments.GetValueOrDefault(name) as int? ?? ifMissing;
    }

    private static Dictionary<string, object> ReadArguments(Tool tool, JsonElement given)
    {
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        if (given.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object))
        {
            throw new Refusal("The arguments must be an object.");
        }

        foreach (var property in given.ValueKind == JsonValueKind.Object ? given.EnumerateObject().ToList() : [])
        {
            if (tool.Arguments.FirstOrDefault(a => a.Name == property.Name) is not { } argument)
            {
                throw new Refusal($"{tool.Name} has no such argument. It takes: {string.Join(", ", tool.Arguments.Select(a => a.Name))}.");
            }

            if (property.Value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (argument.IsNumber)
            {
                // Some models write 5 as 5.0 or "5".
                var text = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.GetRawText();
                values[argument.Name] = decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
                    && number >= 1 && number <= int.MaxValue && number == decimal.Truncate(number)
                        ? (int)number
                        : throw new Refusal($"{argument.Name} must be a whole number from 1.");
            }
            else if (property.Value.ValueKind != JsonValueKind.String)
            {
                throw new Refusal($"{argument.Name} must be a text.");
            }
            else if (property.Value.GetString() is { } text && (text.Length > 0 || argument.CanBeEmpty))
            {
                if (text.Length > MaxNameLength && argument.Name is not ("text" or "description" or "replacement"))
                {
                    throw new Refusal($"{argument.Name} is too long.");
                }

                values[argument.Name] = text.Contains('\0') ? throw new Refusal($"{argument.Name} has a character that is not allowed.") : text;
            }
        }

        return tool.Arguments.FirstOrDefault(a => a.IsRequired && !values.ContainsKey(a.Name)) is { } missing
            ? throw new Refusal($"{missing.Name} is required. {missing.Description}")
            : values;
    }

    /// <summary>The repository, which is not found either if the user or this token may not open it.</summary>
    private async Task<(string Path, RepoAccess Access)> OpenAsync(Call call)
    {
        var parts = call.Text("repository")!.Split('/');
        if (parts.Length == 2 && await access.FindAsync(call.Login.User, parts[0], parts[1], call.Ct) is { } found && call.Login.Covers(found.Repo))
        {
            return (repos.PathOf(found.Repo.Id), found);
        }

        throw new Refusal("There is no such repository, or this token may not open it. list_repositories prints those it may.");
    }

    /// <summary>Only a branch from the list and a commit that is found are accepted, so no text from an agent becomes one.</summary>
    private async Task<(string Id, string Name)> FindCommitAsync(string path, string? name, CancellationToken ct)
    {
        var branches = await reader.ListBranchesAsync(path, ct);
        if (branches.Count == 0)
        {
            throw new Refusal("This repository is still empty.");
        }

        if (name is null)
        {
            return (branches[0].Tip, branches[0].Name);
        }

        return branches.FirstOrDefault(b => b.Name == name) is { } branch ? (branch.Tip, branch.Name)
            : await reader.FindCommitAsync(path, name, ct) is { } commit ? (commit.Info.Id, commit.Info.Id)
            : throw new Refusal("There is no such branch, and no commit with this full id on any branch. list_branches and list_commits print them.");
    }

    private async Task<(TreeEntry Entry, string Commit, string Name, string Path)> FindFileAsync(Call call)
    {
        var (path, _) = await OpenAsync(call);
        var (commit, name) = await FindCommitAsync(path, call.Text("ref"), call.Ct);
        return await files.FindAsync(path, commit, call.Text("path")!.Trim('/'), call.Ct) switch
        {
            null => throw new Refusal($"There is no such file on {name}. list_files prints what is in a folder; names are case-sensitive."),
            { Kind: EntryKind.Folder } => throw new Refusal("This is a folder. Use list_files for it."),
            { Kind: EntryKind.Module } => throw new Refusal("This is a submodule: a commit of another repository, whose files are not here."),
            var entry => (entry, commit, name, path),
        };
    }

    // ---- The tools ----

    private async Task<string> ListRepositoriesAsync(Call call)
    {
        var list = (await access.ListAsync(call.Login.User, call.Ct)).Where(a => call.Login.Covers(a.Repo)).ToList();
        if (list.Count == 0)
        {
            return "This token opens no repository.";
        }

        var answer = new Answer();
        foreach (var item in list)
        {
            var level = (call.Login.Rights < TokenRights.Agent ? RepoLevel.Read : call.Login.Rights == TokenRights.Agent && item.Level > RepoLevel.Read ? RepoLevel.Write : item.Level) switch { RepoLevel.Full => "full access", RepoLevel.Write => call.Login.Rights == TokenRights.Agent ? $"read, and push to {AccessToken.AgentBranches} branches" : "read and write", _ => "read only" };
            if (!answer.Add($"{item.Repo.Owner.Username}/{item.Repo.Name}  ({level}, {(item.Repo.LastPushAt is { } pushed ? $"last push {Time(pushed)}" : "nothing pushed yet")}{(item.Repo.IsArchived ? ", archived" : "")}){(item.Repo.Description.Length > 0 ? "  " + item.Repo.Description : "")}"))
            {
                break;
            }
        }

        return answer.End("the rest is not listed");
    }

    private async Task<string> ListBranchesAsync(Call call)
    {
        var (path, _) = await OpenAsync(call);
        var branches = await reader.ListBranchesAsync(path, call.Ct);
        if (branches.Count == 0)
        {
            return "This repository is still empty.";
        }

        var answer = new Answer();
        foreach (var branch in branches)
        {
            if (!answer.Add($"{branch.Name}{(branch.IsDefault ? "  (default)" : "")}  {branch.Tip}  {Time(branch.CommittedAt)}  {branch.Subject}"))
            {
                break;
            }
        }

        return answer.End("the branches that changed longest ago are not listed");
    }

    private async Task<string> ListTagsAsync(Call call)
    {
        var (path, _) = await OpenAsync(call);
        var (tags, isCut) = await reader.ListTagsAsync(path, call.Ct);
        var answer = new Answer();
        foreach (var tag in tags)
        {
            if (!answer.Add($"{tag.Name}  {tag.Commit ?? "(marks no commit)"}  {Time(tag.CreatedAt)}  {tag.Subject}"))
            {
                break;
            }
        }

        return tags.Count == 0 ? "This repository has no tags." : answer.End("older tags are not listed", isCut);
    }

    private async Task<string> ListFilesAsync(Call call)
    {
        var (path, _) = await OpenAsync(call);
        var (commit, name) = await FindCommitAsync(path, call.Text("ref"), call.Ct);
        var wanted = call.Text("path")?.Trim('/') ?? "";
        if (await files.FindAsync(path, commit, wanted is "." ? "" : wanted, call.Ct) is not { } folder)
        {
            throw new Refusal($"There is no such folder on {name}. Names are case-sensitive.");
        }

        if (folder.Kind != EntryKind.Folder)
        {
            throw new Refusal("This is not a folder. Use read_file for files.");
        }

        var content = await files.ListAsync(path, folder, call.Ct);
        var answer = new Answer();
        answer.Add($"{(folder.Path.Length == 0 ? "Top folder" : folder.Path + "/")} on {name}, {content.Items.Count} entries:");
        foreach (var item in content.Items)
        {
            var line = item.Kind switch
            {
                EntryKind.Folder => $"{item.Path}/",
                EntryKind.Module => $"{item.Path}  (submodule at {item.Id})",
                EntryKind.Link => $"{item.Path}  (symbolic link)",
                _ => string.Create(CultureInfo.InvariantCulture, $"{item.Path}  {item.Size}"),
            };
            if (!answer.Add(line))
            {
                break;
            }
        }

        return answer.End($"a folder shows at most {FileReader.MaxEntries} entries; clone the repository for the rest", content.IsCut);
    }

    private async Task<string> ReadFileAsync(Call call)
    {
        var (entry, commit, name, path) = await FindFileAsync(call);
        var content = await files.ReadAsync(path, entry, call.Ct);
        if (content.IsBinary)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{entry.Path} is a binary file of {entry.Size} bytes.");
        }

        if (content.Lines.Count == 0)
        {
            return $"{entry.Path} is empty.";
        }

        var (start, end) = Range(call, content.Lines.Count);
        var what = entry.Kind == EntryKind.Link ? "symbolic link, its content is where it leads" : Language.Of(entry.Name, content.Lines[0])?.Name ?? "text";
        var answer = new Answer();
        answer.Add($"{entry.Path} on {name} (commit {commit}), {what}, {(content.IsCut ? "more than " : "")}{content.Lines.Count} lines. Line number, tab, text:");
        var next = start;
        while (next <= end && answer.Add(string.Create(CultureInfo.InvariantCulture, $"{next}\t{content.Lines[next - 1]}")))
        {
            next++;
        }

        return next <= content.Lines.Count
            ? answer.End($"continue with start_line {next}", isCut: true)
            : answer.End($"only the first {FileReader.MaxLines} lines or 1 MB of a file can be read here; clone the repository for the rest", content.IsCut);
    }

    private async Task<string> SearchCodeAsync(Call call)
    {
        var (path, _) = await OpenAsync(call);
        var query = CleanQuery(call.Text("query"));
        var where = await FindBranchesAsync(path, call.Text("branch"), call.Ct);
        var result = await search.FindAsync(path, query, where, call.Ct);
        var answer = new Answer();
        var on = where.Count == 1 ? $"on {where[0].Name}" : $"on {where.Count} branches";
        if (result.Names.Count > 0)
        {
            answer.Add($"Names that match {on}:");
            _ = result.Names.All(name => answer.Add(where.Count == 1 ? name.Path : $"{name.Path}  ({name.Branch})"));
            answer.Add("");
        }

        answer.Add(result.Files.Count == 0 ? $"No file has this text {on}." : $"{result.Files.Count} files with this text {on}. Line number, tab, text:");
        foreach (var file in result.Files)
        {
            var from = where.Count == 1 ? "" : file.Branches.Count == where.Count ? "  (all branches)"
                : $"  ({string.Join(", ", file.Branches.Take(5))}{(file.Branches.Count > 5 ? $" and {file.Branches.Count - 5} more" : "")})";
            if (!answer.Add("") || !answer.Add($"=== {file.Path}{from}")
                || !file.Lines.All(line => answer.Add(string.Create(CultureInfo.InvariantCulture, $"{line.Number}\t{line.Text}"))))
            {
                break;
            }

            if (file.HasMore)
            {
                answer.Add("(more lines in this file match)");
            }
        }

        return answer.End(result.IsLate ? "the search took too long and was stopped; search one branch or a rarer text" : "there are more results; search for a longer text", result.IsCut || result.IsLate);
    }

    private async Task<string> ListCommitsAsync(Call call)
    {
        var (path, _) = await OpenAsync(call);
        if (call.Text("query") is { } text)
        {
            return await FindMessagesAsync(call, path, text);
        }

        var (commit, name) = await FindCommitAsync(path, call.Text("ref"), call.Ct);
        IReadOnlyList<CommitInfo> commits;
        string? rest = null;
        if (call.Text("path")?.Trim('/') is { Length: > 0 } file)
        {
            if (call.Arguments.ContainsKey("page"))
            {
                throw new Refusal("page and path do not go together.");
            }

            commits = await reader.ListChangesAsync(path, commit, file, CommitsPerPage + 1, call.Ct);
            rest = commits.Count > CommitsPerPage ? "there are older ones; ask again with the last id as ref" : null;
            commits = [.. commits.Take(CommitsPerPage)];
        }
        else
        {
            var page = call.Number("page", 1);
            var found = await reader.ListCommitsAsync(path, commit, page, CommitsPerPage, call.Ct);
            commits = found.Items;
            rest = found.HasNext ? $"continue with page {page + 1}" : null;
        }

        if (commits.Count == 0)
        {
            return $"No commits found on {name}.";
        }

        var answer = new Answer();
        foreach (var item in commits)
        {
            answer.Add(Line(item));
        }

        return answer.End(rest ?? "", rest is not null);
    }

    private async Task<string> FindMessagesAsync(Call call, string path, string text)
    {
        if (call.Text("path") is not null || call.Arguments.ContainsKey("page"))
        {
            throw new Refusal("query does not go together with path or page.");
        }

        var query = CleanQuery(text);
        var where = await FindBranchesAsync(path, call.Text("ref"), call.Ct);
        var result = await search.FindCommitsAsync(path, query, where, call.Ct);
        if (result.IsLate)
        {
            throw new Refusal("The search took too long and was stopped. Search one branch.");
        }

        if (result.Items.Count == 0)
        {
            return "No commit has this text in its message.";
        }

        var answer = new Answer();
        foreach (var (info, line) in result.Items)
        {
            answer.Add(Line(info));
            if (line is not null)
            {
                answer.Add($"    {line}");
            }
        }

        return answer.End("there are more; search for a longer text", result.IsCut);
    }

    private static string CleanQuery(string? text) => CodeSearch.Clean(text)
        ?? throw new Refusal($"query must have {CodeSearch.MinQueryLength} to {CodeSearch.MaxQueryLength} characters.");

    /// <summary>One branch, or all for "*". The default one if there is no name.</summary>
    private async Task<IReadOnlyList<BranchInfo>> FindBranchesAsync(string path, string? wanted, CancellationToken ct)
    {
        var branches = await reader.ListBranchesAsync(path, ct);
        IReadOnlyList<BranchInfo> where = wanted switch
        {
            null => [.. branches.Take(1)],
            "*" => branches,
            _ => [.. branches.Where(b => b.Name == wanted)],
        };
        return where.Count > 0 ? where
            : throw new Refusal(branches.Count == 0 ? "This repository is still empty." : "There is no such branch. list_branches prints them.");
    }

    private async Task<string> ShowCommitAsync(Call call)
    {
        var (path, access) = await OpenAsync(call);
        var (id, _) = await FindCommitAsync(path, call.Text("commit"), call.Ct);
        var commit = await reader.FindCommitAsync(path, id, call.Ct)
            ?? throw new Refusal("There is no such branch any more. It was deleted or changed at this moment; list_branches prints what there is.");
        var diff = await reader.ReadDiffAsync(path, commit, call.Ct);
        var shown = FindChanged(call, diff, "This commit");
        var answer = new Answer();
        answer.Add($"commit {commit.Info.Id}");
        answer.Add($"parents {(commit.Parents.Count == 0 ? "none, this is a first commit" : string.Join(' ', commit.Parents))}");
        answer.Add($"author {commit.Info.Author}{With(commit.Info)}, {Time(commit.Info.CommittedAt)}");
        await AddChecksAsync(answer, access.Repo.Id, id, call.Ct);
        answer.Add("");
        answer.AddWords(commit.Info.Subject);
        if (commit.Body.Length > 0)
        {
            answer.Add("");
            answer.AddWords(commit.Body);
        }

        AddChanges(answer, diff, shown);
        return answer.End("this is not everything; pass path to see one file", diff.IsCut && call.Text("path") is null);
    }

    /// <summary>All files of a change, or the one that was asked for.</summary>
    private static IReadOnlyList<FileDiff> FindChanged(Call call, CommitDiff diff, string what)
    {
        if (call.Text("path")?.Trim('/') is not { Length: > 0 } file)
        {
            return diff.Files;
        }

        IReadOnlyList<FileDiff> shown = [.. diff.Files.Where(f => f.Path == file || f.OldPath == file)];
        return shown.Count > 0 ? shown
            : throw new Refusal(diff.IsCut ? $"{what} changed too much to show all of it, and this file is not in the shown part." : $"{what} did not change this file.");
    }

    private static void AddChanges(Answer answer, CommitDiff diff, IReadOnlyList<FileDiff> shown, bool hasNumbers = false)
    {
        answer.Add("");
        answer.Add(string.Create(CultureInfo.InvariantCulture, $"{diff.FileCount} files changed, {diff.Added} lines added, {diff.Removed} removed"));
        foreach (var item in shown)
        {
            var from = item.OldPath is { } old && old != item.Path ? $" (from {old})" : "";
            if (!answer.Add("") || !answer.Add($"=== {item.Path}{from}: {item.Change.ToString().ToLowerInvariant()}{(item.IsBinary ? ", binary" : $", +{item.Added} -{item.Removed}")}"))
            {
                break;
            }

            foreach (var line in item.Lines)
            {
                var mark = line.Kind switch { DiffLineKind.Added => "+", DiffLineKind.Removed => "-", DiffLineKind.Context => " ", _ => "" };
                if (!answer.Add($"{(hasNumbers && line.Kind != DiffLineKind.Note ? $"{line.New ?? line.Old} " : "")}{mark}{line.Text}"))
                {
                    break;
                }
            }

            if (item.IsCut)
            {
                answer.Add("(more changes in this file are not shown)");
            }
        }
    }

    private async Task<string> ListPullRequestsAsync(Call call)
    {
        var (_, access) = await OpenAsync(call);
        var state = call.Text("state")?.ToLowerInvariant() switch
        {
            null or "" or "open" => PullState.Open,
            "merged" => PullState.Merged,
            "closed" => PullState.Closed,
            _ => throw new Refusal("state must be open, merged or closed."),
        };
        var page = call.Number("page", 1);
        var (items, hasNext) = await pulls.ListAsync(access.Repo.Id, state, page, call.Ct);
        if (items.Count == 0)
        {
            return $"There are no {state.ToString().ToLowerInvariant()} pull requests{(page > 1 ? " on this page" : "")}.";
        }

        var answer = new Answer();
        foreach (var (pull, comments, approvals, objections) in items)
        {
            answer.Add($"#{pull.Number}  {pull.Title}  ({pull.Source} into {pull.Target}, by {SpeakerOf(pull.Author, pull.Agent)}, {Time(pull.CreatedAt)}; {approvals} approvals, {objections} want changes, {comments} comments)");
        }

        return answer.End($"continue with page {page + 1}", hasNext);
    }

    private async Task<PullRequest> FindPullAsync(Call call, RepoAccess access) =>
        await pulls.FindAsync(access.Repo.Id, call.Number("number", 0), call.Ct)
            ?? throw new Refusal("There is no such pull request. list_pull_requests prints the numbers.");

    private static string SpeakerOf(User user, string? agent) => agent is null ? user.Username : $"{agent} (agent of {user.Username})";

    private async Task<string> OpenPullRequestAsync(Call call)
    {
        var (path, access) = await OpenAsync(call);
        if (!PullService.CanTalk(access))
        {
            throw new Refusal("This repository is archived. Nothing can be written there.");
        }

        if (call.Login.Rights == TokenRights.Agent && !call.Text("source")!.StartsWith(AccessToken.AgentBranches, StringComparison.Ordinal))
        {
            throw new Refusal($"With a token for agents, source must begin with {AccessToken.AgentBranches}. Push your work to such a branch first.");
        }

        var branches = await reader.ListBranchesAsync(path, call.Ct);
        BranchInfo Find(string name) => branches.FirstOrDefault(b => b.Name == name) ?? throw new Refusal($"There is no branch {name}. list_branches prints them. Push it first.");
        var source = Find(call.Text("source")!);
        var target = call.Text("target") is { } name ? Find(name) : branches.FirstOrDefault(b => b.IsDefault) ?? throw new Refusal("The repository has no default branch. Name a target.");
        var (title, description) = (call.Text("title")!, call.Text("description") ?? "");
        if (string.IsNullOrWhiteSpace(title) || title.Length > PullService.MaxTitleLength || description.Length > PullService.MaxTextLength)
        {
            throw new Refusal($"title must have 1 to {PullService.MaxTitleLength} characters, description at most {PullService.MaxTextLength}.");
        }

        var (result, number) = await pulls.OpenAsync(call.Login.User, access, path, source, target, title, description, call.Ct, call.Login.Name,
            (call.Text("reviewers") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        if (result.Status != OpStatus.Ok && number > 0)
        {
            throw new Refusal($"#{number} is already open for these branches. Your pushes to {source.Name} are in it; use comment_on_pull_request to say more.");
        }

        Expect(result, $" {source.Name} must have commits that {target.Name} lacks, and a common history with it.");
        return $"#{number} is open: {source.Name} into {target.Name}. read_pull_request shows it.";
    }

    private async Task<string> CommentAsync(Call call)
    {
        var (_, access) = await OpenAsync(call);
        var pull = await FindPullAsync(call, access);
        CheckWords(call, access, pull);
        Expect(await pulls.SayAsync(call.Login.User, access, pull, PullEventKind.Comment, call.Text("text"), source: null, seen: null, call.Login.Name));
        return $"Your comment is on #{pull.Number}.";
    }

    private Task<string> CommentOnLineAsync(Call call) => SayOnLineAsync(call, isOld: call.Text("side")?.ToLowerInvariant() switch
    {
        null or "new" => false,
        "old" => true,
        _ => throw new Refusal("side must be new or old."),
    }, _ => null);

    private Task<string> SuggestFixAsync(Call call) =>
        SayOnLineAsync(call, isOld: false, path => new ProposedFix(path, call.Number("start_line", call.Number("line", 0)), call.Text("replacement") ?? ""));

    private async Task<string> SayOnLineAsync(Call call, bool isOld, Func<string, ProposedFix?> fixIn)
    {
        var (repoPath, access) = await OpenAsync(call);
        var pull = await FindPullAsync(call, access);
        CheckWords(call, access, pull);
        var branches = await reader.ListBranchesAsync(repoPath, call.Ct);
        var (source, target) = (branches.FirstOrDefault(b => b.Name == pull.Source), branches.FirstOrDefault(b => b.Name == pull.Target));
        if (pull.State != PullState.Open || source is null || target is null)
        {
            throw new Refusal("This pull request is not open any more, or one of its branches is gone. comment_on_pull_request still works.");
        }

        if (!source.Tip.Equals(call.Text("commit"), StringComparison.OrdinalIgnoreCase))
        {
            throw new Refusal($"The last commit is {source.Tip} by now. Call read_pull_request again and use its line numbers.");
        }

        var files = (await reader.PreviewMergeAsync(repoPath, source, target, call.Ct)).Diff.Files;
        var (path, line) = (call.Text("path"), call.Number("line", 0));
        if (files.FirstOrDefault(f => f.Path == path) is not { } file)
        {
            throw new Refusal($"This pull request does not change {path}. It changes: {string.Join(", ", files.Take(50).Select(f => f.Path))}.");
        }

        if (LineTalk.FindLine(file, isOld, line) is not { } index)
        {
            throw new Refusal($"Line {line} is not among those that read_pull_request shows of {path}. Choose one that is, or use comment_on_pull_request.");
        }

        var fix = fixIn(repoPath);
        if (fix is not null && (fix.FirstLine > line || line - fix.FirstLine >= PullService.MaxFixLines || LineTalk.FindLine(file, isOld: false, fix.FirstLine) is null))
        {
            throw new Refusal($"start_line must be a shown line before line, and at most {PullService.MaxFixLines} lines can be replaced.");
        }

        var (result, id) = await pulls.SayOnLineAsync(call.Login.User, access, pull, files, source, hasMoved: false, path, isOld, line, call.Text("text"), call.Login.Name, fix);
        Expect(result, fix is null ? "" : " A fix must differ from the lines, and it must be clear where they are in the branch. Otherwise use comment_on_line.");

        // So that a wrong number is noticed.
        return $"Your {(fix is null ? "comment" : "suggestion")} [{id}] is on {path}, line {line}:\n{file.Lines[index].Text}";
    }

    private async Task<string> AnswerCommentAsync(Call call)
    {
        var (_, access) = await OpenAsync(call);
        var pull = await FindPullAsync(call, access);
        CheckWords(call, access, pull);
        var id = call.Number("comment", 0);
        if (!pull.Events.Exists(e => e.Id == id && e.Path is not null))
        {
            throw new Refusal("There is no such comment on a line. read_pull_request prints their numbers in brackets.");
        }

        Expect(await pulls.AnswerAsync(call.Login.User, access, pull, id, call.Text("text"), call.Login.Name));
        return $"Your answer to [{id}] is on #{pull.Number}.";
    }

    /// <summary>What the pages say in Turkish.</summary>
    private static void CheckWords(Call call, RepoAccess access, PullRequest pull)
    {
        if (!PullService.CanTalk(access))
        {
            throw new Refusal("This repository is archived. Nothing can be written there.");
        }

        if (string.IsNullOrWhiteSpace(call.Text("text")) || call.Text("text")!.Length > PullService.MaxTextLength)
        {
            throw new Refusal($"text must have 1 to {PullService.MaxTextLength} characters.");
        }

        if (pull.Events.Count(e => e.Agent is not null) >= PullService.MaxAgentEvents || pull.Events.Count >= PullService.MaxEvents)
        {
            throw new Refusal($"There are too many comments on this pull request. Agents may write {PullService.MaxAgentEvents}.");
        }
    }

    private static void Expect(OpResult result, string hint = "")
    {
        if (result.Status != OpStatus.Ok)
        {
            throw new Refusal($"This was not accepted, and nothing was written.{hint}");
        }
    }

    private async Task<string> ReadPullRequestAsync(Call call)
    {
        var (path, access) = await OpenAsync(call);
        var pull = await FindPullAsync(call, access);
        var branches = await reader.ListBranchesAsync(path, call.Ct);
        var (source, target) = (branches.FirstOrDefault(b => b.Name == pull.Source), branches.FirstOrDefault(b => b.Name == pull.Target));
        var isOpen = pull.State == PullState.Open;
        var (from, into) = isOpen ? (source?.Tip, target?.Tip) : (pull.HeadId, pull.BaseId);
        var preview = isOpen && source is not null && target is not null ? await reader.PreviewMergeAsync(path, source, target, call.Ct) : null;
        var diff = preview?.Diff ?? (from is not null && into is not null && !isOpen ? (await reader.ReadChangesSinceAsync(path, from, into, call.Ct))?.Diff : null);
        var shown = diff is null ? [] : FindChanged(call, diff, "This pull request");

        var answer = new Answer();
        answer.Add($"#{pull.Number} {pull.Title}");
        answer.Add($"{pull.State.ToString().ToLowerInvariant()}, {pull.Source} into {pull.Target}, by {SpeakerOf(pull.Author, pull.Agent)}, {Time(pull.CreatedAt)}");
        if (isOpen)
        {
            answer.Add(preview switch
            {
                null => "cannot be merged: one of its branches is gone",
                { Ahead: 0 } => "nothing to merge",
                { IsRelated: false } => "cannot be merged: the branches have no common commit",
                { Conflicts.Count: > 0 } => $"conflicts in: {string.Join(", ", preview.Conflicts.Select(c => c.Path))}",
                _ => "no conflicts",
            });
        }

        if (pull.Calls.Where(c => c.IsReviewer).Select(c => c.User.Username).ToList() is { Count: > 0 } asked)
        {
            answer.Add($"asked to review it: {string.Join(", ", asked)}");
        }

        if (from is not null)
        {
            answer.Add($"last commit: {from}");
            await AddChecksAsync(answer, access.Repo.Id, from, call.Ct);
        }

        if (pull.Description.Length > 0)
        {
            answer.Add("");
            answer.AddWords(pull.Description);
        }

        foreach (var entry in pull.Events)
        {
            var deed = entry.Kind switch
            {
                PullEventKind.Comment => "wrote",
                PullEventKind.Approved => "approved",
                PullEventKind.ChangesRequested => "asked for changes",
                _ => entry.Kind.ToString().ToLowerInvariant(),
            };
            answer.Add("");
            var place = entry.Path is not null ? $" [{entry.Id}] on {entry.Path} line {entry.Line} {(entry.IsOld ? "before" : "after")} the change"
                : entry.ReplyToId is { } answered ? $" in answer to [{answered}]" : "";
            answer.Add($"--- {SpeakerOf(entry.User, entry.Agent)} {deed}{place}, {Time(entry.At)}{(entry.CommitId is { } id ? $", at commit {id}" : "")}{(entry.DoneBy is { } by ? $" (marked as done by {by.Username})" : "")}");
            _ = entry.Quote.Split('\n').Where(line => line.Length > 0).All(line => answer.Add($"> {line}"));
            answer.AddWords(entry.Text);
            if (entry.Fix is not null)
            {
                answer.Add($"suggested fix for {(entry.FixLines == 1 ? "this line" : $"lines {entry.Line - entry.FixLines + 1} to {entry.Line}")}{(entry.FixedBy is { } made ? $", applied in commit {made}" : ", not applied")}:");
                _ = LineTalk.ReadFix(entry).All(line => answer.Add($"{(line.Kind == DiffLineKind.Added ? '+' : '-')}{line.Text}"));
            }
        }

        if (from is not null && into is not null)
        {
            var (commits, hasMore) = await reader.ListBetweenAsync(path, from, into, CommitsPerPage, call.Ct);
            answer.Add("");
            answer.Add(hasMore ? $"the newest {commits.Count} commits:" : $"{commits.Count} commits:");
            _ = commits.All(commit => answer.Add(Line(commit)));
        }

        if (diff is not null)
        {
            AddChanges(answer, diff, shown, hasNumbers: true);
        }

        return answer.End("this is not everything; pass path to see the changes of one file", diff is { IsCut: true } && call.Text("path") is null);
    }

    private async Task<string> FindLineOriginsAsync(Call call)
    {
        var (entry, commit, name, path) = await FindFileAsync(call);
        var content = await files.ReadAsync(path, entry, call.Ct);
        if (content.IsBinary || content.Lines.Count == 0)
        {
            return $"{entry.Path} is {(content.IsBinary ? "a binary file" : "empty")}.";
        }

        var (start, end) = Range(call, content.Lines.Count);
        var origins = await reader.FindOriginsAsync(path, commit, entry.Path, end, call.Ct);
        var commits = await reader.DescribeAsync(path, [.. origins.Skip(start - 1).OfType<string>().Distinct()], call.Ct);
        var answer = new Answer();
        answer.Add($"{entry.Path} on {name}, lines {start}-{end} of {content.Lines.Count}. Lines, then the commit they came with:");
        for (int from = start, to; from <= end; from = to + 1)
        {
            for (to = from; to < end && origins[to] == origins[from - 1]; to++)
            {
            }

            if (!answer.Add($"{from}-{to}  {(origins[from - 1] is { } id && commits.TryGetValue(id, out var info) ? Line(info) : "unknown")}"))
            {
                return answer.End($"continue with start_line {from}");
            }
        }

        return answer.End($"continue with start_line {end + 1}", isCut: end < content.Lines.Count);
    }

    // ---- Text ----

    private static (int Start, int End) Range(Call call, int count)
    {
        var start = call.Number("start_line", 1);
        return start <= count
            ? (start, (int)Math.Min(start - 1L + call.Number("line_count", DefaultLines), count))
            : throw new Refusal($"The file has only {count} lines{(count == FileReader.MaxLines ? " that can be read here" : "")}.");
    }

    /// <summary>What other programs, such as a build server, found out about a commit.</summary>
    private async Task AddChecksAsync(Answer answer, int repoId, string commit, CancellationToken ct)
    {
        foreach (var check in (await checks.ListAsync(repoId, [commit], ct))[commit])
        {
            answer.Add($"check {check.Name}: {check.State.ToString().ToLowerInvariant()}{(check.Text.Length > 0 ? $", {check.Text}" : "")}{(check.Link is null ? "" : $" ({check.Link})")}");
        }
    }

    private static string Line(CommitInfo commit) => $"{commit.Id}  {Time(commit.CommittedAt)}  {commit.Author}{With(commit)}: {(commit.Subject.Length > 0 ? commit.Subject : "(no message)")}";

    private static string With(CommitInfo commit) => commit.CoAuthors.Count == 0 ? "" : $" with {string.Join(", ", commit.CoAuthors)}";

    private static string Time(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    /// <summary>Lines up to the greatest length. What does not fit is left out, and the end says so.</summary>
    private sealed class Answer
    {
        private readonly StringBuilder _text = new();
        private bool _isFull;

        /// <summary>
        /// What people wrote, set off from what the server says: otherwise a comment could go on with a line that looks like the head of
        /// the next one, by somebody else.
        /// </summary>
        public bool AddWords(string text) => text.Length == 0 || text.Split('\n').All(line => Add(line.Length == 0 ? "" : "    " + line));

        /// <summary>False if there is no more room.</summary>
        public bool Add(string line)
        {
            // It is one line, whatever the names in it have.
            if (line.Any(IsBreak))
            {
                line = string.Concat(line.TrimEnd('\r').Select(c => IsBreak(c) ? '\uFFFD' : c));
            }

            if (line.Length > MaxLineLength)
            {
                line = line[..(char.IsHighSurrogate(line[MaxLineLength - 1]) ? MaxLineLength - 1 : MaxLineLength)] + "… (line cut)";
            }

            _isFull |= _text.Length + line.Length + 1 > MaxLength;
            if (!_isFull)
            {
                _text.Append(line).Append('\n');
            }

            return !_isFull;
        }

        private static bool IsBreak(char c) => char.IsControl(c) && c != '\t' || c is '\u2028' or '\u2029';

        public string End(string rest, bool isCut = false)
        {
            if (_isFull || isCut)
            {
                _text.Append("\n(truncated: ").Append(rest).Append(")\n");
            }

            return _text.ToString().TrimEnd('\n');
        }
    }
}
