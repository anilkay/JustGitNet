using System.Globalization;
using JustGitNet.Access;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class StatsModel(
    AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, FileReader files, PullService pulls, TimeProvider time, ILogger<StatsModel> logger)
    : PathPageModel(access, repos, reader, options, files)
{
    public const int MaxPeople = 15;
    private const int MaxLanguages = 5;

    // Both read all of the repository, which can be long.
    private static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(10);

    // This compares every file that was changed. The rest of the page does not wait for it much longer.
    private static readonly TimeSpan MaxLinesTime = TimeSpan.FromSeconds(5);

    public static readonly IReadOnlyList<string> Days = ["Pazartesi", "Salı", "Çarşamba", "Perşembe", "Cuma", "Cumartesi", "Pazar"];

    private static readonly string[] Months = ["Oca", "Şub", "Mar", "Nis", "May", "Haz", "Tem", "Ağu", "Eyl", "Eki", "Kas", "Ara"];

    /// <summary>Null for an empty repository, and when it took too long.</summary>
    public CommitStats? Stats { get; private set; }

    /// <summary>Null as well when that took too long.</summary>
    public LineStats? Lines { get; private set; }

    public PullStats Pulls { get; private set; } = null!;

    /// <summary>The largest languages with their share of the code; the rest is one entry at the end.</summary>
    public IReadOnlyList<(string Name, double Share)> Languages { get; private set; } = [];

    public int FileCount { get; private set; }

    public async Task<IActionResult> OnGetAsync(string owner, string repo, string? branch, CancellationToken ct)
    {
        if (!await FindAsync(owner, repo, path: null, branch, commit: null, ct))
        {
            return NotFound();
        }

        if (Branch is null)
        {
            return Page();
        }

        var now = time.GetUtcNow();
        Pulls = await pulls.CountMergedAsync(Access.Repo.Id, Branch.Name, now, ct);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(MaxTime);
        var lines = CountLinesAsync(now, ct);
        try
        {
            var counting = Reader.CountCommitsAsync(DiskPath, Tip, now, limit.Token);
            var measuring = Files.MeasureAsync(DiskPath, Tip, limit.Token);
            await Task.WhenAll(counting, measuring);
            (var languages, FileCount) = await measuring;
            double total = languages.Sum(language => language.Size);
            Languages = [.. languages.Take(MaxLanguages).Select(language => (language.Name, language.Size / total))];
            if (languages.Count > MaxLanguages)
            {
                Languages = [.. Languages, ("Diğer", languages.Skip(MaxLanguages).Sum(language => language.Size) / total)];
            }

            Stats = await counting;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("The statistics of {Repo} took too long", FullName);
        }

        Lines = await lines;
        return Page();
    }

    private async Task<LineStats?> CountLinesAsync(DateTimeOffset now, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(MaxLinesTime);
        try
        {
            return await Reader.CountLinesAsync(DiskPath, Tip, now, limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Counting the lines of {Repo} took too long", FullName);
            return null;
        }
    }

    public static string MonthOf(DateOnly day) => Months[day.Month - 1];

    public static string DateOf(DateOnly day) => string.Create(CultureInfo.InvariantCulture, $"{day.Day} {MonthOf(day)} {day.Year}");

    /// <summary>"12.345", as it is written in Turkish.</summary>
    public static string Count(long value) => value.ToString("#,0", CultureInfo.InvariantCulture).Replace(',', '.');

    /// <summary>How long something took, in the unit that says enough.</summary>
    public static string Duration(TimeSpan time) =>
        time.TotalMinutes < 1 ? "1 dakikadan az"
        : time.TotalHours < 1 ? $"{(int)time.TotalMinutes} dakika"
        : time.TotalDays < 2 ? $"{(int)time.TotalHours} saat"
        : $"{(int)time.TotalDays} gün";

    /// <summary>A bar for each week that has something, in a drawing as wide as there are weeks and as high as the scale.</summary>
    public static string Bars(IReadOnlyList<int> weeks) =>
        string.Concat(weeks.Index().Where(week => week.Item > 0).Select(week => string.Create(CultureInfo.InvariantCulture, $"M{week.Index} 0h.8v-{week.Item}h-.8z")));

    /// <summary>"%12", as it is written in Turkish.</summary>
    public static string Percent(double share) => share < 0.01 ? "<%1" : string.Create(CultureInfo.InvariantCulture, $"%{Math.Round(share * 100)}");

    /// <summary>For the attributes of a drawing.</summary>
    public static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
