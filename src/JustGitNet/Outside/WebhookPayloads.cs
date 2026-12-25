using System.Text.Encodings.Web;
using System.Text.Json;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Outside;

/// <summary>
/// Writes what a webhook receives. The names are those of GitHub's "push" and "pull_request" events, because most programs
/// that wait for them already understand those.
/// </summary>
public sealed class WebhookPayloads(AppDbContext db, GitRunner git, RepoService repos)
{
    private const int MaxCommits = 20;
    private const int MaxMessageLength = 4000;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed record Person(string Name, string? Email = null, string? Login = null);

    private sealed record Commit(string Id, string Message, string Timestamp, string Url, Person Author);

    /// <summary>Null if the repository is gone.</summary>
    public async Task<string?> WriteAsync(int repoId, string username, string address, RefCommand command, CancellationToken ct)
    {
        if (await DescribeAsync(repoId, address, ct) is not var (repository, url, defaultBranch))
        {
            return null;
        }

        var commits = command.IsDelete ? [] : await ListCommitsAsync(repos.PathOf(repoId), command, defaultBranch, url, ct);
        var isForced = !command.IsCreate && !command.IsDelete
            && (await git.RunAsync(["--git-dir", repos.PathOf(repoId), "merge-base", "--is-ancestor", command.OldId, command.NewId], ct)).ExitCode != 0;
        return JsonSerializer.Serialize(
            new
            {
                Ref = command.RefName,
                Before = command.OldId,
                After = command.NewId,
                Created = command.IsCreate,
                Deleted = command.IsDelete,
                Forced = isForced,
                Repository = repository,
                Pusher = new Person(username),
                Sender = new Person(username, Login: username),
                Compare = $"{url}/pushes",
                Commits = commits,
                HeadCommit = commits.Count > 0 ? commits[^1] : null,
            },
            Json);
    }

    /// <summary>Null if the pull request is gone together with its repository.</summary>
    public async Task<string?> WritePullAsync(int repoId, string username, string address, int number, string action, CancellationToken ct)
    {
        if (await DescribeAsync(repoId, address, ct) is not var (repository, url, _)
            || await db.PullRequests.AsNoTracking().Include(p => p.Author).SingleOrDefaultAsync(p => p.RepositoryId == repoId && p.Number == number, ct) is not { } pull)
        {
            return null;
        }

        async Task<string?> TipAsync(string branch) =>
            await git.RunAsync(["--git-dir", repos.PathOf(repoId), "rev-parse", "--verify", "--quiet", "--end-of-options", $"refs/heads/{branch}"], ct) is { ExitCode: 0 } found
                ? found.Output.Trim() : null;

        return JsonSerializer.Serialize(
            new
            {
                Action = action,
                Number = number,
                PullRequest = new
                {
                    pull.Number,
                    pull.Title,
                    Body = pull.Description,
                    State = pull.State == PullState.Open ? "open" : "closed",
                    Merged = pull.State == PullState.Merged,
                    MergeCommitSha = pull.MergeId,
                    HtmlUrl = $"{url}/pulls/{number}",
                    User = new Person(pull.Author.Username, Login: pull.Author.Username),
                    Head = new { Ref = pull.Source, Sha = pull.HeadId ?? await TipAsync(pull.Source) },
                    Base = new { Ref = pull.Target, Sha = pull.BaseId ?? await TipAsync(pull.Target) },
                },
                Repository = repository,
                Sender = new Person(username, Login: username),
            },
            Json);
    }

    /// <summary>For the button that tries a webhook.</summary>
    public async Task<string?> WritePingAsync(int repoId, string username, string address, CancellationToken ct) =>
        await DescribeAsync(repoId, address, ct) is var (repository, _, _)
            ? JsonSerializer.Serialize(new { Zen = "Merhaba, JustGitNet'ten.", Repository = repository, Sender = new Person(username, Login: username) }, Json)
            : null;

    private async Task<(object Repository, string Url, string DefaultBranch)?> DescribeAsync(int repoId, string address, CancellationToken ct)
    {
        if (await db.Repositories.AsNoTracking().Include(r => r.Owner).SingleOrDefaultAsync(r => r.Id == repoId, ct) is not { } repo)
        {
            return null;
        }

        var name = $"{repo.Owner.Username}/{repo.Name}";
        var head = await git.RunAsync(["--git-dir", repos.PathOf(repoId), "symbolic-ref", "--short", "HEAD"], ct);
        var url = $"{address}/{name}";
        var description = new
        {
            repo.Id,
            repo.Name,
            FullName = name,
            Owner = new Person(repo.Owner.Username, Login: repo.Owner.Username),
            Private = true,
            HtmlUrl = url,
            CloneUrl = $"{url}.git",
            DefaultBranch = head.Output.Trim(),
        };
        return (description, url, head.Output.Trim());
    }

    /// <summary>The newest ones, the oldest of them first. None for a tag on something else than a commit.</summary>
    private async Task<IReadOnlyList<Commit>> ListCommitsAsync(string path, RefCommand command, string defaultBranch, string url, CancellationToken ct)
    {
        // Of a new branch, what the default branch does not have. A new default branch has no other to be compared to.
        var known = !command.IsCreate ? command.OldId
            : command.RefName != $"refs/heads/{defaultBranch}" ? $"refs/heads/{defaultBranch}" : null;
        const int fields = 5;
        var result = await git.RunAsync(
            ["--git-dir", path, "log", "-z", $"-n{MaxCommits}", "--format=%H%x00%an%x00%ae%x00%cI%x00%B", command.NewId, .. known is null ? [] : new[] { $"^{known}" }, "--"],
            ct, MaxMessageLength);
        return result.ExitCode != 0
            ? []
            : [.. result.Output.Split('\0').Chunk(fields).Where(f => f.Length == fields).Reverse()
                .Select(f => new Commit(f[0], f[4].TrimEnd('\n'), f[3], $"{url}/commit/{f[0]}", new Person(f[1], f[2])))];
    }
}
