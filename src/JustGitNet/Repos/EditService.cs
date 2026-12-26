using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Outside;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Repos;

/// <summary>Small changes to a file on the page, for which nobody should have to clone. Each is a commit, and a push in the list of pushes.</summary>
public sealed class EditService(
    AppDbContext db, AccessService access, LineFixer fixer, SecretScanner scanner, PushLog pushes, PullService pulls, ImportService imports, TimeProvider time,
    ILogger<EditService> logger)
{
    public const int MaxMessageLength = 5000;

    private const string BranchPrefix = "refs/heads/";

    /// <summary>Whether the user could save a change somewhere: on the branch itself, or on a new one.</summary>
    public static bool CanEdit(RepoAccess repo) => repo.Level >= RepoLevel.Write && !repo.Repo.IsArchived;

    /// <summary>Whether the user may save it on this branch without a pull request.</summary>
    public async Task<bool> MayPushAsync(User user, RepoAccess repo, string branch, CancellationToken ct = default) =>
        CanEdit(repo) && (await access.BranchRightsAsync(user, repo, ct))(branch).CanPush;

    /// <summary>A name for a new branch that no other has.</summary>
    public static string SuggestBranch(User user, IReadOnlyCollection<BranchInfo> branches)
    {
        for (var number = 1; ; number++)
        {
            // Without a slash: next to a branch "ali" there can be none called "ali/...".
            var name = $"{user.Username}-duzenleme-{number}";
            if (!branches.Any(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                return name;
            }
        }
    }

    /// <param name="branch">From the list of the repository.</param>
    /// <param name="seen">The commit whose file the user has changed: the branch's last one at that time.</param>
    /// <param name="newBranch">Where the commit goes instead; null for the branch itself.</param>
    public async Task<OpResult> SaveAsync(
        User user, RepoAccess repo, string repoPath, BranchInfo branch, string seen, string path, string text, string? message, string? newBranch)
    {
        if (!CanEdit(repo))
        {
            return OpResult.Forbidden;
        }

        var goal = newBranch ?? branch.Name;
        if (newBranch is not null && (!BranchPattern.IsValid(newBranch) || newBranch.EndsWith('*')))
        {
            return OpResult.Invalid("Bu, geçerli bir branch adı değil.");
        }

        if (!await MayPushAsync(user, repo, goal))
        {
            return OpResult.Invalid(newBranch is null
                ? $"{goal} branch'ine doğrudan commit edemezsiniz. Yeni bir branch seçip PR açın."
                : $"{goal} adında bir branch açma yetkiniz yok. Başka bir ad seçin.");
        }

        if (await imports.IsRunningAsync(repo.Repo.Id))
        {
            return OpResult.Invalid("Bu repo şu anda içe aktarılıyor. Bitince yeniden deneyin.");
        }

        var words = string.Concat((message ?? "").ReplaceLineEndings("\n").Where(c => !char.IsControl(c) || c is '\n' or '\t')).Trim();
        if (words.Length > MaxMessageLength || text.Length > TreeEditor.MaxLength)
        {
            return OpResult.Invalid(words.Length > MaxMessageLength ? $"Mesaj en fazla {MaxMessageLength} karakter olabilir." : "Dosya burada kaydedilemeyecek kadar büyük.");
        }

        var me = PullService.PersonOf(user.Username);
        await using var objects = await TemporaryObjects.CreateAsync(repoPath, logger, CancellationToken.None);
        var commit = await fixer.CommitTextAsync(repoPath, branch.Tip, seen, path, text, words.Length > 0 ? words + "\n" : $"Update {path}\n", me, me, objectFolder: objects.Folder);
        if (commit is null || commit == branch.Tip)
        {
            return OpResult.Invalid(commit is null
                ? "Siz yazarken bu dosyada aynı yer değişti, bu yüzden kaydedilmedi. Metninizi kopyalayıp dosyanın yeni hâlini açın."
                : "Dosyada bir değişiklik yok.");
        }

        if (await scanner.ScanAsync(repoPath, objects.Folder, [commit]) is var scan && (scan.IsCut || scan.Findings.Count > 0))
        {
            return OpResult.Invalid(scan.Findings.Count > 0 ? "Metinde şifre ya da anahtar var, bu yüzden kaydedilmedi." : SecretScanner.NoTime);
        }

        objects.Keep(repoPath);

        var change = new RefCommand(newBranch is null ? branch.Tip : new string('0', commit.Length), commit, BranchPrefix + goal);
        if (!await pushes.ChangeAsync(user, repo.Repo.Id, repoPath, change))
        {
            return OpResult.Invalid(newBranch is null ? "Branch bu sırada değişti, bu yüzden kaydedilmedi. Yeniden deneyin." : $"{goal} adında bir branch açılamadı. Başka bir ad seçin.");
        }

        var now = time.GetUtcNow();
        await db.Repositories.Where(r => r.Id == repo.Repo.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.LastPushAt, now));
        await pulls.SettleAsync(user, repo.Repo.Id, repoPath, [change]);
        return OpResult.Ok;
    }
}
