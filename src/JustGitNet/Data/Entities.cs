namespace JustGitNet.Data;

public sealed class User
{
    public int Id { get; set; }
    public required string Username { get; set; }
    public required string PasswordHash { get; set; }

    /// <summary>Changes whenever existing sessions must stop working.</summary>
    public required string SecurityStamp { get; set; }

    public bool IsAdmin { get; set; }
    public bool IsActive { get; set; }

    /// <summary>The user does not want the git line: it is neither shown nor continued.</summary>
    public bool IsJourneyOff { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Stands in for the password in git, and only there. Its user can revoke it on its own.</summary>
public sealed class AccessToken
{
    /// <summary>What the branches of agents begin with.</summary>
    public const string AgentBranches = "agent/";

    public int Id { get; set; }
    public int UserId { get; set; }
    public required string Name { get; set; }

    /// <summary>The only repository it opens; null for all that its user may open.</summary>
    public int? RepositoryId { get; set; }

    public Repository? Repository { get; set; }

    /// <summary>Whether it refuses to push, also where its user may.</summary>
    public bool IsReadOnly { get; set; }

    /// <summary>Whether agents may comment on pull requests with it though it is limited to reading. Without that limit they may in any case.</summary>
    public bool CanComment { get; set; }

    /// <summary>Whether it is for an agent that works on its own: it pushes to branches that begin with AgentBranches only, and opens pull requests from there.</summary>
    public bool IsForAgent { get; set; }

    /// <summary>SHA-256 of the token. The token itself is shown once and never stored.</summary>
    public required string Hash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
}

/// <summary>Something to try once while learning git. The numbers are stored.</summary>
public enum Station
{
    Token = 1,
    Clone = 2,
    Push = 3,
    Branch = 4,
    Commit = 5,
    Preview = 6,
    Merge = 7,
    Tag = 8,
}

/// <summary>A station a user has reached.</summary>
public sealed class StationVisit
{
    public int UserId { get; set; }
    public Station Station { get; set; }
    public DateTimeOffset ReachedAt { get; set; }

    /// <summary>Whether a page has already told the user about it.</summary>
    public bool IsSeen { get; set; }
}

public sealed class Repository
{
    public int Id { get; set; }
    public int OwnerId { get; set; }
    public User Owner { get; set; } = null!;
    public required string Name { get; set; }

    /// <summary>One line that tells others what this is; empty if nobody wrote one.</summary>
    public string Description { get; set; } = "";

    /// <summary>Nobody can push any more, not even its owner.</summary>
    public bool IsArchived { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastPushAt { get; set; }

    /// <summary>When git last tidied it up.</summary>
    public DateTimeOffset? MaintainedAt { get; set; }
}

/// <summary>One push that changed something. It is written once and never changed.</summary>
public sealed class Push
{
    public int Id { get; set; }
    public int RepositoryId { get; set; }
    public int UserId { get; set; }
    public User User { get; set; } = null!;
    public DateTimeOffset PushedAt { get; set; }

    /// <summary>How many refs it changed besides the listed ones.</summary>
    public int MoreRefs { get; set; }

    /// <summary>Made with a button of the page, not with git.</summary>
    public bool IsUndo { get; set; }

    /// <summary>The number of the pull request whose button made it.</summary>
    public int? PullNumber { get; set; }

    /// <summary>The name of the token, if it is one for agents.</summary>
    public string? Agent { get; set; }

    /// <summary>The name of the other server, if a sync brought it and nobody pushed.</summary>
    public string? SyncedFrom { get; set; }

    /// <summary>The user asked to skip the search for secrets.</summary>
    public bool IsUnchecked { get; set; }

    public List<PushedRef> Refs { get; set; } = [];
}

/// <summary>The numbers are stored.</summary>
public enum RefChange
{
    Created = 1,
    Updated = 2,

    /// <summary>The old commit is not in the history of the new one, or a tag was moved.</summary>
    Rewritten = 3,
    Deleted = 4,
}

public sealed class PushedRef
{
    public int Id { get; set; }
    public int PushId { get; set; }
    public Push Push { get; set; } = null!;
    public required string RefName { get; set; }
    public string? OldId { get; set; }
    public string? NewId { get; set; }
    public RefChange Change { get; set; }

    /// <summary>Commits it brought, and commits it took off. Null if that cannot be counted.</summary>
    public int? Added { get; set; }

    public int? Lost { get; set; }

    /// <summary>The hidden ref that keeps the old commit; null if there is nothing to undo, or no longer.</summary>
    public string? KeptAs { get; set; }
}

/// <summary>The numbers are stored.</summary>
public enum PullState
{
    Open = 1,
    Merged = 2,
    Closed = 3,
}

/// <summary>Somebody's request to merge one branch into another. The branches are known by name, so either can be gone.</summary>
public sealed class PullRequest
{
    public int Id { get; set; }
    public int RepositoryId { get; set; }

    /// <summary>Counted from 1 in each repository.</summary>
    public int Number { get; set; }

    public required string Title { get; set; }
    public required string Description { get; set; }
    public required string Source { get; set; }
    public required string Target { get; set; }
    public int AuthorId { get; set; }
    public User Author { get; set; } = null!;

    /// <summary>The name of the token, if an agent opened it for the author.</summary>
    public string? Agent { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public PullState State { get; set; } = PullState.Open;

    /// <summary>When it was merged or closed; like the ids below, null as long as it is open.</summary>
    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>Where the target and the source were just before. Hidden refs keep both.</summary>
    public string? BaseId { get; set; }

    public string? HeadId { get; set; }

    /// <summary>The commit made by the button; null if it was merged with git.</summary>
    public string? MergeId { get; set; }

    public List<PullEvent> Events { get; set; } = [];
    public List<PullCall> Calls { get; set; } = [];
}

/// <summary>The numbers are stored.</summary>
public enum PullEventKind
{
    Comment = 1,
    Approved = 2,
    ChangesRequested = 3,
    Merged = 4,
    Closed = 5,
    Reopened = 6,
}

/// <summary>Something said or done about a pull request.</summary>
public sealed class PullEvent
{
    public int Id { get; set; }
    public int PullRequestId { get; set; }
    public int UserId { get; set; }
    public User User { get; set; } = null!;
    public DateTimeOffset At { get; set; }
    public PullEventKind Kind { get; set; }
    public string Text { get; set; } = "";

    /// <summary>The name of the token, if an agent wrote it for the user.</summary>
    public string? Agent { get; set; }

    /// <summary>The last commit of the source that a review or a comment on a line is about.</summary>
    public string? CommitId { get; set; }

    /// <summary>Of a comment on a single line: the file, and the line's number before or after the change.</summary>
    public string? Path { get; set; }

    public bool IsOld { get; set; }
    public int? Line { get; set; }

    /// <summary>The line and what stood before it, as LineTalk.Quote writes them.</summary>
    public string Quote { get; set; } = "";

    /// <summary>What a comment proposes in the place of its line and those before it: whole lines, or nothing to delete them. Null if it proposes nothing.</summary>
    public string? Fix { get; set; }

    /// <summary>How many lines the proposal replaces, the last of them being the comment's own.</summary>
    public int FixLines { get; set; }

    /// <summary>The number of the first of them in the source's file, as of CommitId. A merge can show it at another number.</summary>
    public int FixStart { get; set; }

    /// <summary>The commit that a click on the page has made of the proposal.</summary>
    public string? FixedBy { get; set; }

    /// <summary>The comment on a line that this one answers.</summary>
    public int? ReplyToId { get; set; }

    /// <summary>Who has said that nothing is left to do about a comment on a line.</summary>
    public int? DoneById { get; set; }

    public User? DoneBy { get; set; }
}

/// <summary>Somebody who was called to a pull request: to review it, by name in a text, or both.</summary>
public sealed class PullCall
{
    public int PullRequestId { get; set; }
    public int UserId { get; set; }
    public User User { get; set; } = null!;
    public bool IsReviewer { get; set; }

    /// <summary>The newest PullEvent that names the user; 0 for the description; null if nothing does.</summary>
    public int? NamedIn { get; set; }
}

/// <summary>How far a user has read what is said about a pull request.</summary>
public sealed class PullLook
{
    public int PullRequestId { get; set; }
    public int UserId { get; set; }

    /// <summary>The newest PullEvent at that time, or 0.</summary>
    public int LastEventId { get; set; }
}

/// <summary>From the best to the worst, so that the greatest is the word for several.</summary>
public enum CheckState
{
    Success,
    Pending,
    Failure,
}

/// <summary>What another program found out about a commit.</summary>
public sealed class CommitCheck
{
    public int Id { get; set; }
    public int RepositoryId { get; set; }
    public required string CommitId { get; set; }

    /// <summary>What was checked, such as "build". There is one result of each name.</summary>
    public required string Name { get; set; }

    public CheckState State { get; set; }
    public string Text { get; set; } = "";
    public string? Link { get; set; }

    /// <summary>Whose token it came with.</summary>
    public int UserId { get; set; }

    public User User { get; set; } = null!;
    public DateTimeOffset At { get; set; }
}

/// <summary>A repository that is being filled from another server, or where that has failed. Gone when it is done.</summary>
public sealed class RepoImport
{
    public int RepositoryId { get; set; }
    public required string Url { get; set; }
    public DateTimeOffset StartedAt { get; set; }

    /// <summary>Null as long as it is going on.</summary>
    public string? Error { get; set; }
}

/// <summary>A repository on another server that is kept the same as one here.</summary>
public sealed class Mirror
{
    public int RepositoryId { get; set; }
    public required string Url { get; set; }
    public required string Username { get; set; }

    public SyncDirection Direction { get; set; }

    /// <summary>Who set it up. What comes from the other server is recorded under this name.</summary>
    public int? UserId { get; set; }

    /// <summary>Encrypted, because the server needs it itself again. Empty for a public repository that is only read.</summary>
    public required string ProtectedToken { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Something here may not be there yet.</summary>
    public bool IsPending { get; set; }

    /// <summary>The last attempt, and what went wrong if something did.</summary>
    public DateTimeOffset? LastSyncAt { get; set; }

    public string? LastError { get; set; }

    /// <summary>How often in a row the other server could not be reached at all.</summary>
    public int Failures { get; set; }
}

/// <summary>The numbers are stored.</summary>
public enum SyncDirection
{
    /// <summary>The other server follows this one.</summary>
    Out = 0,

    /// <summary>This one follows the other.</summary>
    In = 1,

    Both = 2,
}

/// <summary>An address that hears of each push.</summary>
public sealed class Webhook
{
    public int Id { get; set; }
    public int RepositoryId { get; set; }

    /// <summary>The server only. What follows is often a secret itself: whoever knows such an address may write to a chat with it.</summary>
    public required string Url { get; set; }

    /// <summary>The whole address, encrypted. Null for one from before there was this; then Url has all of it until the next start.</summary>
    public string? ProtectedUrl { get; set; }

    /// <summary>Signs the messages. Encrypted, because the server needs it itself again.</summary>
    public required string ProtectedSecret { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The last attempt: the status code if there was an answer, and what went wrong if something did.</summary>
    public DateTimeOffset? LastSentAt { get; set; }

    public int? LastStatus { get; set; }
    public string? LastError { get; set; }
}

public enum AccessLevel
{
    Read,
    Write,
}

public sealed class RepositoryAccess
{
    public int RepositoryId { get; set; }
    public int UserId { get; set; }
    public User User { get; set; } = null!;
    public AccessLevel Level { get; set; }

    /// <summary>Allows force pushes and branch deletion. Only an admin grants it, and only with write access.</summary>
    public bool CanForce { get; set; }
}

public sealed class BranchRule
{
    public int Id { get; set; }
    public int RepositoryId { get; set; }
    public required string Pattern { get; set; }

    /// <summary>
    /// How many approvals a pull request needs before it can be merged into such a branch, which then takes no commits in
    /// any other way. Null if it does.
    /// </summary>
    public int? Approvals { get; set; }

    /// <summary>The names of the checks that must have passed as well, one on each line. Only asked for together with Approvals.</summary>
    public string Checks { get; set; } = "";

    public List<BranchRuleUser> Users { get; set; } = [];
}

public sealed class BranchRuleUser
{
    public int BranchRuleId { get; set; }
    public int UserId { get; set; }
    public User User { get; set; } = null!;
    public bool CanForce { get; set; }
}

/// <summary>
/// One change to accounts, permissions or settings. It has names and no ids, so that it still says the same when what it tells
/// of is gone. It is written once and never changed.
/// </summary>
public sealed class AuditEntry
{
    public int Id { get; set; }
    public DateTimeOffset At { get; set; }

    /// <summary>Null for a command on the server itself.</summary>
    public string? Actor { get; set; }

    /// <summary>"owner/repo", as it was called then.</summary>
    public string? RepoName { get; set; }

    public required string Text { get; set; }
}
