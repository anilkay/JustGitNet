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
