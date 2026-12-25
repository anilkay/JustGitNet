using JustGitNet.Accounts;
using JustGitNet.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Pages.Admin;

/// <summary>Only admins get here; Program.cs protects the whole folder.</summary>
public sealed class LogModel(AuditLog audit, AppDbContext db) : PageModel
{
    public AuditPage Log { get; private set; } = null!;

    public string? Search { get; private set; }

    public int PageNumber { get; private set; }

    /// <summary>The names on this page that still lead to a repository.</summary>
    public IReadOnlySet<string> Known { get; private set; } = new HashSet<string>();

    public async Task<IActionResult> OnGetAsync(string? q, [FromQuery(Name = "page")] int number = 1, CancellationToken ct = default)
    {
        if (number < 1)
        {
            return NotFound();
        }

        (Search, PageNumber) = (q, number);
        Log = await audit.ReadAsync(q, number, ct);
        var names = Log.Entries.Select(e => e.RepoName).OfType<string>().Distinct().ToList();
        Known = (await db.Repositories.Select(r => r.Owner.Username + "/" + r.Name).Where(name => names.Contains(name)).ToListAsync(ct)).ToHashSet();
        return Page();
    }

    public string LinkTo(int page) => $"/admin/log?page={page}{(string.IsNullOrEmpty(Search) ? "" : $"&q={Uri.EscapeDataString(Search)}")}";
}
