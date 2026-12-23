using JustGitNet.Accounts;
using JustGitNet.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

/// <summary>Runs the real application on a real port, with its own temporary data folder.</summary>
public class AppFixture : IAsyncLifetime
{
    private readonly Dictionary<string, string> _settings = [];
    private Factory? _factory;

    public string DataPath { get; } = Path.Combine(Path.GetTempPath(), "justgitnet-tests", Guid.NewGuid().ToString("N"));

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

    public Task<User> AddUserAsync(string name, string password = "parola-12345", bool admin = false) =>
        WithServiceAsync<IServiceProvider, User>(async services =>
        {
            var result = await services.GetRequiredService<AccountService>().CreateAsync(name, password, admin);
            Assert.Equal(new OpResult(OpStatus.Ok), result);
            return await services.GetRequiredService<AppDbContext>().Users.AsNoTracking().SingleAsync(u => u.Username == name);
        });

    public Task<User> ReloadAsync(User user) =>
        WithServiceAsync<AppDbContext, User>(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id));

    private sealed class Factory(string dataPath, Dictionary<string, string> settings) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("JustGitNet:DataPath", dataPath);
            builder.UseSetting("Logging:LogLevel:Default", "None");
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }
        }
    }
}

public static class TestFiles
{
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
