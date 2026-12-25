using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JustGitNet.Pages.Admin;

/// <summary>Only admins get here; Program.cs protects the whole folder.</summary>
public sealed class StorageModel(StorageService storage) : PageModel
{
    public StorageReport Report { get; private set; } = null!;

    public async Task OnGetAsync(CancellationToken ct) => Report = await storage.ReadAsync(ct);

    public IActionResult OnPostMaintain(int repoId)
    {
        storage.Maintain(repoId);
        return Redirect("/admin/storage");
    }
}
