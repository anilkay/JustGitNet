using JustGitNet.Access;
using JustGitNet.Data;
using JustGitNet.Repos;

namespace JustGitNet.Git;

/// <summary>A ref the user may not change, with the reason to show.</summary>
public sealed record DeniedRef(string RefName, string Message);

public sealed record PushDecision(IReadOnlyList<DeniedRef> Denied, bool DenyNonFastForwards);

/// <summary>Turns a user's branch rights into what git must refuse in one push.</summary>
public static class PushPolicy
{
    private const string BranchPrefix = "refs/heads/";

    /// <param name="commands">What the push asks for.</param>
    /// <param name="rights">The user's rights on a branch.</param>
    /// <param name="atomic">
    /// The user asked for all or nothing. Git leaves hidden refs out of that promise, so it is kept here.
    /// </param>
    /// <param name="isAgent">The token is one for agents, which leaves everything but their own branches alone.</param>
    public static PushDecision Decide(IReadOnlyList<RefCommand> commands, Func<string, BranchRights> rights, bool atomic, bool isAgent = false)
    {
        var denied = new List<DeniedRef>();
        var denyNonFastForwards = false;
        foreach (var command in commands)
        {
            if (command.RefName.StartsWith(PushLog.HiddenPrefix, StringComparison.OrdinalIgnoreCase))
            {
                denied.Add(new DeniedRef(command.RefName, $"{PushLog.HiddenPrefix} sunucuya ayrılmıştır."));
                continue;
            }

            if (isAgent && !command.RefName.StartsWith(BranchPrefix + AccessToken.AgentBranches, StringComparison.Ordinal))
            {
                denied.Add(new DeniedRef(command.RefName, $"bu token yalnızca {AccessToken.AgentBranches} ile başlayan branch'lere push yapabilir."));
                continue;
            }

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
            var right = rights(branch);
            var (canPush, canForce) = right;
            if (right.OnlyByPull)
            {
                // Somebody has to make the branch before there can be a pull request into it.
                if (!command.IsCreate)
                {
                    denied.Add(new DeniedRef(command.RefName, command.IsDelete
                        ? $"{branch} branch'i yalnızca PR ile değişir, silinemez."
                        : $"{branch} branch'i yalnızca PR ile değişir. Başka bir branch'e push'layıp PR açın."));
                }
            }
            else if (command.IsDelete && !(canPush && canForce))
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

        if (atomic && denied.Count > 0)
        {
            var names = denied.Select(d => d.RefName).ToHashSet(StringComparer.Ordinal);
            denied.AddRange(commands.Where(command => !names.Contains(command.RefName))
                .Select(command => new DeniedRef(command.RefName, $"{command.RefName} gönderilmedi (--atomic).")));
        }

        return new PushDecision(denied, denyNonFastForwards);
    }
}
