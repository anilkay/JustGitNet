using JustGitNet.Data;
using JustGitNet.Git;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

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
    public async Task Hook_that_git_does_not_run_is_noticed()
    {
        var git = app.Services.GetRequiredService<GitRunner>();
        Assert.True(await SecretGate.IsWorkingAsync(git, Path.Combine(app.DataPath, "hooks"), NullLogger.Instance));

        // On a disk without programs git acts as if there were none.
        var empty = Directory.CreateDirectory(Path.Combine(app.DataPath, "tmp", "bos")).FullName;
        Assert.False(await SecretGate.IsWorkingAsync(git, empty, NullLogger.Instance));
        await File.WriteAllTextAsync(Path.Combine(empty, "pre-receive"), "#!/bin/sh\nexit 0\n");
        Assert.False(await SecretGate.IsWorkingAsync(git, empty, NullLogger.Instance));
    }

    [Fact]
    public void Data_folder_is_closed_to_other_users()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const UnixFileMode mine = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        const UnixFileMode group = mine | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
        Assert.Equal(mine, File.GetUnixFileMode(app.DataPath));

        var folder = Directory.CreateDirectory(Path.Combine(app.DataPath, "tmp", "acik")).FullName;
        File.SetUnixFileMode(folder, group | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        Assert.True(DataFolder.Prepare(folder));
        Assert.Equal(mine, File.GetUnixFileMode(folder));

        // Somebody has opened it to a group on purpose.
        File.SetUnixFileMode(folder, group);
        Assert.True(DataFolder.Prepare(folder));
        Assert.Equal(group, File.GetUnixFileMode(folder));
    }

    [Theory]
    [InlineData("git version 2.39.5", false)]
    [InlineData("git version 1.99.1", false)]
    [InlineData("git version 2.40.0", true)]
    [InlineData("git version 2.52.0.windows.1", true)]
    [InlineData("git version 3.0.0-rc1", true)]
    [InlineData("git version 2.39.5 (Apple Git-154)", false)]
    [InlineData("something else", true)]
    public void Old_git_is_told_from_new(string printed, bool isGood)
    {
        var fault = Startup.FindFault(printed);
        Assert.Equal(isGood, fault is null);
        if (!isGood)
        {
            Assert.Contains("en az 2.40", fault);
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
