using JustGitNet.Data;
using JustGitNet.Git;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

public class StartupTests(AppFixture app) : IClassFixture<AppFixture>
{
    [Fact]
    public void App_starts_and_creates_database()
    {
        Assert.True(File.Exists(Path.Combine(app.DataPath, "app.db")));
        Assert.True(Directory.Exists(Path.Combine(app.DataPath, "repos")));
        Assert.True(Directory.Exists(Path.Combine(app.DataPath, "keys")));
    }

    [Fact]
    public async Task Missing_git_stops_startup()
    {
        var broken = new AppFixture().With("JustGitNet:GitPath", "no-such-git");
        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(broken.InitializeAsync);
            Assert.Contains("git bulunamadı", error.Message);
        }
        finally
        {
            await broken.DisposeAsync();
        }
    }

    [Fact]
    public async Task Leftover_migration_lock_does_not_block_startup()
    {
        // Stays behind when the process is killed at the wrong moment.
        await app.WithServiceAsync((AppDbContext db) => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"__EFMigrationsLock\" (\"Id\", \"Timestamp\") VALUES (1, '2026-01-01 00:00:00+00:00')"));
        try
        {
            await Startup.InitializeAsync(app.Services).WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            await app.WithServiceAsync((AppDbContext db) => db.Database.ExecuteSqlRawAsync("DELETE FROM \"__EFMigrationsLock\""));
        }
    }

    [Fact]
    public async Task Repo_name_is_unique_ignoring_case()
    {
        var owner = await app.AddUserAsync("ali");
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Repositories.Add(new Repository { OwnerId = owner.Id, Name = "Proje", CreatedAt = DateTimeOffset.UtcNow });
        db.Repositories.Add(new Repository { OwnerId = owner.Id, Name = "proje", CreatedAt = DateTimeOffset.UtcNow });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Runner_ignores_machine_config()
    {
        var result = await app.Services.GetRequiredService<GitRunner>().RunAsync(["config", "--list", "--show-scope"]);

        Assert.Equal(0, result.ExitCode);
        var scopes = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\t')[0]);
        Assert.DoesNotContain("system", scopes);
        Assert.DoesNotContain("global", scopes);
    }
}
