using System.Collections.Concurrent;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

/// <summary>Runs the real application on a real port, with its own temporary data folder.</summary>
public class AppFixture : IAsyncLifetime
{
    private readonly Dictionary<string, string> _settings = [];
    private readonly ConcurrentDictionary<string, string> _tokens = [];
    private Factory? _factory;

    public string DataPath { get; init; } = Path.Combine(Path.GetTempPath(), "justgitnet-tests", Guid.NewGuid().ToString("N"));

    public Uri BaseAddress => _factory!.ClientOptions.BaseAddress;

    public IServiceProvider Services => _factory!.Services;

    public AppFixture With(string key, string value)
    {
        _settings[key] = value;
        return this;
    }

    public virtual Task InitializeAsync()
    {
        _factory = new Factory(DataPath, _settings);
        _factory.UseKestrel(0);
        _factory.StartServer();
        return Task.CompletedTask;
    }

    public virtual async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        TestFiles.DeleteFolder(DataPath);
    }

    public async Task<T> WithServiceAsync<TService, T>(Func<TService, Task<T>> action)
        where TService : notnull
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    /// <summary>The user gets an access token for git too, see <see cref="TokenOf"/>.</summary>
    public async Task<User> AddUserAsync(string name, string password = "parola-12345", bool admin = false)
    {
        var user = await AddUserWithoutTokenAsync(name, password, admin);
        var (result, token) = await WithServiceAsync((AccessTokenService tokens) => tokens.CreateAsync(user, "test"));
        Assert.Equal(OpResult.Ok, result);
        _tokens[name] = token!;
        return user;
    }

    public string TokenOf(string username) => _tokens[username];

    public Task<User> AddUserWithoutTokenAsync(string name, string password = "parola-12345", bool admin = false) =>
        WithServiceAsync<IServiceProvider, User>(async services =>
        {
            var result = await services.GetRequiredService<AccountService>().CreateAsync(name, password, admin);
            Assert.Equal(new OpResult(OpStatus.Ok), result);
            return await services.GetRequiredService<AppDbContext>().Users.AsNoTracking().SingleAsync(u => u.Username == name);
        });

    public Task<User> ReloadAsync(User user) =>
        WithServiceAsync<AppDbContext, User>(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id));

    public async Task<Repository> AddRepoAsync(User owner, string name)
    {
        var (result, repo) = await WithServiceAsync((RepoService repos) => repos.CreateAsync(owner, name));
        Assert.Equal(OpResult.Ok, result);
        repo!.Owner = owner;
        return repo;
    }

    /// <summary>Sets access directly, including states that only an admin could reach.</summary>
    public Task GrantAsync(Repository repo, User user, AccessLevel level, bool force = false) =>
        WithServiceAsync(async (AppDbContext db) =>
        {
            await db.RepositoryAccess.Where(a => a.RepositoryId == repo.Id && a.UserId == user.Id).ExecuteDeleteAsync();
            db.RepositoryAccess.Add(new RepositoryAccess { RepositoryId = repo.Id, UserId = user.Id, Level = level, CanForce = force });
            return await db.SaveChangesAsync();
        });

    public Task AddRuleAsync(Repository repo, string pattern, params (User User, bool Force)[] users) =>
        WithServiceAsync((AppDbContext db) =>
        {
            db.BranchRules.Add(new BranchRule
            {
                RepositoryId = repo.Id,
                Pattern = pattern,
                Users = users.Select(u => new BranchRuleUser { UserId = u.User.Id, CanForce = u.Force }).ToList(),
            });
            return db.SaveChangesAsync();
        });

    public string PathOf(Repository repo) => Path.Combine(DataPath, "repos", $"{repo.Id}.git");

    /// <summary>The repository is consistent and holds no remains of an unfinished push.</summary>
    public async Task AssertIntactAsync(Repository repo)
    {
        var path = PathOf(repo);
        var check = await Services.GetRequiredService<GitRunner>().RunAsync(["--git-dir", path, "fsck", "--full"]);
        Assert.True(check.ExitCode == 0, check.Output + check.Error);
        Assert.Empty(Directory.GetDirectories(Path.Combine(path, "objects"), "tmp_objdir-*"));
        Assert.Empty(Directory.GetFiles(path, "*.lock", SearchOption.AllDirectories));
    }

    private sealed class Factory(string dataPath, Dictionary<string, string> settings) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("JustGitNet:DataPath", dataPath);
            builder.UseSetting("Logging:LogLevel:Default", "None");
            builder.UseSetting("Logging:LogLevel:Microsoft", "None");
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }
        }
    }
}

public static class TestFiles
{
    /// <summary>Tests that run at the same time make previews too, so their folders get a moment to disappear.</summary>
    public static async Task AssertNoPreviewFoldersAsync()
    {
        static string[] Find() => Directory.GetDirectories(Path.GetTempPath(), JustGitNet.Git.GitReader.TemporaryPrefix + "*");
        var seen = Find();
        for (var i = 0; i < 100 && seen.Any(Directory.Exists); i++)
        {
            await Task.Delay(100);
        }

        Assert.DoesNotContain(seen, Directory.Exists);
    }

    /// <summary>Deletes a folder including git's read-only object files.</summary>
    public static void DeleteFolder(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(path, recursive: true);
    }
}
