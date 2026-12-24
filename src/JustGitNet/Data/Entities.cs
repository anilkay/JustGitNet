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
    public int Id { get; set; }
    public int UserId { get; set; }
    public required string Name { get; set; }

    /// <summary>The only repository it opens; null for all that its user may open.</summary>
    public int? RepositoryId { get; set; }

    public Repository? Repository { get; set; }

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
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastPushAt { get; set; }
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
    public List<BranchRuleUser> Users { get; set; } = [];
}

public sealed class BranchRuleUser
{
    public int BranchRuleId { get; set; }
    public int UserId { get; set; }
    public User User { get; set; } = null!;
    public bool CanForce { get; set; }
}
