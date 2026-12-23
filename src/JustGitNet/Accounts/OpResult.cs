namespace JustGitNet.Accounts;

public enum OpStatus
{
    Ok,
    Invalid,
    Forbidden,
    NotFound,
}

/// <summary>Outcome of a change. The message, when there is one, is shown to the user.</summary>
public sealed record OpResult(OpStatus Status, string? Message = null)
{
    public static readonly OpResult Ok = new(OpStatus.Ok);
    public static readonly OpResult Forbidden = new(OpStatus.Forbidden);
    public static readonly OpResult NotFound = new(OpStatus.NotFound);

    public static OpResult Invalid(string message) => new(OpStatus.Invalid, message);
}
