using JustGitNet.Access;

namespace JustGitNet.Git;

/// <summary>A ref the user may not change, with the reason to show.</summary>
public sealed record DeniedRef(string RefName, string Message);

public sealed record PushDecision(IReadOnlyList<DeniedRef> Denied, bool DenyNonFastForwards);

/// <summary>Turns a user's branch rights into what git must refuse in one push.</summary>
public static class PushPolicy
{
    private const string BranchPrefix = "refs/heads/";

    public static PushDecision Decide(IReadOnlyList<RefCommand> commands, Func<string, BranchRights> rights)
    {
        var denied = new List<DeniedRef>();
        var denyNonFastForwards = false;
        foreach (var command in commands)
        {
            if (!command.RefName.StartsWith(BranchPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue; // Tags and the like have no rules; write access was already checked.
            }

            if (!command.RefName.StartsWith(BranchPrefix, StringComparison.Ordinal))
            {
                // On a case-insensitive disk this is a real branch, but git's own checks would miss it.
                denied.Add(new DeniedRef(command.RefName, "geçersiz branch adı."));
                continue;
            }

            var branch = command.RefName[BranchPrefix.Length..];
            var (canPush, canForce) = rights(branch);
            if (command.IsDelete && !(canPush && canForce))
            {
                denied.Add(new DeniedRef(command.RefName, $"{branch} branch'ini silme yetkiniz yok."));
            }
            else if (!canPush)
            {
                denied.Add(new DeniedRef(command.RefName, $"{branch} branch'ine push yetkiniz yok."));
            }
            else
            {
                denyNonFastForwards |= !canForce;
            }
        }

        return new PushDecision(denied, denyNonFastForwards);
    }
}
