using JustGitNet.Access;
using JustGitNet.Data;
using JustGitNet.Repos;

namespace JustGitNet.Git;

/// <summary>A ref the user may not change, with the reason to show.</summary>
public sealed record DeniedRef(string RefName, string Message);

public sealed record PushDecision(IReadOnlyList<DeniedRef> Denied, bool DenyNonFastForwards)
{
    /// <summary>
    /// What git must hide to refuse the denied refs and no others. It hides all names below a hidden one too ("a/b" with "a"), so the
    /// allowed ones among them are named with a "!". Of the rules that fit a name git takes the last, and here that is the longest.
    /// </summary>
    /// <param name="maxShown">Beyond so many allowed ones, or so many characters, all below a denied name are refused: a command has an end.</param>
    public IReadOnlyList<string> HideRules(IReadOnlyList<RefCommand> commands, int maxShown, int maxLength)
    {
        var denied = Denied.Select(d => d.RefName).ToHashSet(StringComparer.Ordinal);
        var shown = commands.Select(c => c.RefName).Where(name => !denied.Contains(name) && IsBelowDenied(name)).Distinct().ToList();
        if (shown.Count > maxShown || shown.Sum(name => name.Length) > maxLength)
        {
            shown.Clear();
        }

        return [.. denied.Select(name => (Name: name, Rule: name)).Concat(shown.Select(name => (Name: name, Rule: "!" + name))).OrderBy(r => r.Name.Length).Select(r => r.Rule)];

        bool IsBelowDenied(string name)
        {
            for (var slash = name.IndexOf('/'); slash >= 0; slash = name.IndexOf('/', slash + 1))
            {
                if (denied.Contains(name[..slash]))
                {
                    return true;
                }
            }

            return false;
        }
    }
}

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
    /// <param name="taken">On a disk that does not tell large letters from small ones: the refs there are.</param>
    public static PushDecision Decide(
        IReadOnlyList<RefCommand> commands, Func<string, BranchRights> rights, bool atomic, bool isAgent = false, IReadOnlyCollection<string>? taken = null)
    {
        var names = taken?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var denied = new List<DeniedRef>();
        var denyNonFastForwards = false;
        foreach (var command in commands)
        {
            if (command.RefName.StartsWith(PushLog.HiddenPrefix, StringComparison.OrdinalIgnoreCase))
            {
                denied.Add(new DeniedRef(command.RefName, $"{PushLog.HiddenPrefix} sunucuya ayrılmıştır."));
                continue;
            }

            // Such a name leads to the file of the other branch, while git's own checks compare it exactly.
            if (names is not null && !names.Add(command.RefName) && names.TryGetValue(command.RefName, out var known) && known != command.RefName)
            {
                denied.Add(new DeniedRef(command.RefName, $"{command.RefName}: bunun yalnızca büyük/küçük harfi farklı olanı var ({known}). Bu sunucunun diski ikisini ayıramaz."));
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
            var refused = denied.Select(d => d.RefName).ToHashSet(StringComparer.Ordinal);
            denied.AddRange(commands.Where(command => !refused.Contains(command.RefName))
                .Select(command => new DeniedRef(command.RefName, $"{command.RefName} gönderilmedi (--atomic).")));
        }

        return new PushDecision(denied, denyNonFastForwards);
    }
}
