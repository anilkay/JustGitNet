using System.Globalization;
using JustGitNet.Access;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace JustGitNet.Pages.Repo;

public sealed class StatsModel(
    AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, FileReader files, TimeProvider time, ILogger<StatsModel> logger)
    : PathPageModel(access, repos, reader, options, files)
{
    public const int MaxPeople = 15;
    private const int MaxLanguages = 5;

    // Both read all of the repository, which can be long.
    private static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(10);

    public static readonly IReadOnlyList<string> Days = ["Pazartesi", "Salı", "Çarşamba", "Perşembe", "Cuma", "Cumartesi", "Pazar"];

    private static readonly string[] Months = ["Oca", "Şub", "Mar", "Nis", "May", "Haz", "Tem", "Ağu", "Eyl", "Eki", "Kas", "Ara"];

    /// <summary>Null for an empty repository, and when it took too long.</summary>
    public CommitStats? Stats { get; private set; }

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

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(MaxTime);
        try
        {
            var counting = Reader.CountCommitsAsync(DiskPath, Tip, time.GetUtcNow(), limit.Token);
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

        return Page();
    }

    public static string MonthOf(DateOnly day) => Months[day.Month - 1];

    public static string DateOf(DateOnly day) => string.Create(CultureInfo.InvariantCulture, $"{day.Day} {MonthOf(day)} {day.Year}");

    /// <summary>"%12", as it is written in Turkish.</summary>
    public static string Percent(double share) => share < 0.01 ? "<%1" : string.Create(CultureInfo.InvariantCulture, $"%{Math.Round(share * 100)}");

    /// <summary>For the attributes of a drawing.</summary>
    public static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
