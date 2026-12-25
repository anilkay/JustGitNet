using System.ComponentModel;
using JustGitNet.Data;
using JustGitNet.Git;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace JustGitNet;

public static class Startup
{
    /// <summary>Prepares the data folder and database, and stops with a clear message if git is missing.</summary>
    public static async Task InitializeAsync(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<AppOptions>>().Value;
        Directory.CreateDirectory(options.ReposPath);
        Directory.CreateDirectory(options.KeysPath);
        await SecretGate.InstallAsync(options.HooksPath);

        await RequireGitAsync(services.GetRequiredService<GitRunner>(), options.GitPath);

        await using var scope = services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>().Database;

        // Migrating takes a lock that stays behind if the process is killed, so not without a reason.
        if ((await database.GetPendingMigrationsAsync()).Any())
        {
            await database.MigrateAsync();
        }
    }

    private static async Task RequireGitAsync(GitRunner git, string path)
    {
        try
        {
            var result = await git.RunAsync(["--version"]);
            if (result.ExitCode == 0)
            {
                return;
            }
        }
        catch (Win32Exception)
        {
            // Reported below, together with a git that starts but does not work.
        }

        throw new InvalidOperationException(
            $"git bulunamadı veya çalışmıyor: '{path}'. git'i kurun ya da JustGitNet:GitPath ayarına tam yolunu yazın.");
    }
}
