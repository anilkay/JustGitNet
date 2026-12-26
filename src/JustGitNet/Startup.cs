using System.ComponentModel;
using System.Text.RegularExpressions;
using JustGitNet.Data;
using JustGitNet.Git;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace JustGitNet;

public static partial class Startup
{
    private static readonly Version OldestGit = new(2, 40);

    [GeneratedRegex(@"[0-9]{1,4}\.[0-9]{1,4}")]
    private static partial Regex VersionPattern();

    /// <summary>Prepares the data folder and database, and stops with a clear message if git is missing.</summary>
    public static async Task InitializeAsync(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<AppOptions>>().Value;
        if (!DataFolder.Prepare(options.DataPath))
        {
            services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(Startup).FullName!).LogWarning(
                "Other users of this machine can look into {Folder}, and it belongs to somebody else, so this cannot be changed here. Take their rights away: chmod o-rwx", options.DataPath);
        }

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

    /// <summary>What is wrong with a git that calls itself so, or null. Older ones lack commands and safeguards that are relied on here.</summary>
    public static string? FindFault(string printed) =>
        VersionPattern().Match(printed) is { Success: true } match && Version.Parse(match.Value) is var version && version < OldestGit
            ? $"git {version} çok eski: en az {OldestGit} gerekiyor. git'i güncelleyin ya da JustGitNet:GitPath ayarına yenisinin tam yolunu yazın." : null;

    /// <summary>For the server, which takes pushes. Without the hook nobody would look for secrets in them.</summary>
    public static async Task RequireHookAsync(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<AppOptions>>().Value;
        if (!await SecretGate.IsWorkingAsync(services.GetRequiredService<GitRunner>(), options.HooksPath, services.GetRequiredService<ILogger<SecretGate>>()))
        {
            throw new InvalidOperationException(
                $"git, push'larda şifre arayan programı çalıştıramadı: '{options.HooksPath}'. Veri klasörünün diskinde program çalıştırılabilmeli (noexec ile bağlanmış olmamalı) ve sunucuda sh bulunmalı.");
        }
    }

    private static async Task RequireGitAsync(GitRunner git, string path)
    {
        try
        {
            var result = await git.RunAsync(["--version"]);
            if (result.ExitCode == 0)
            {
                if (FindFault(result.Output) is { } fault)
                {
                    throw new InvalidOperationException(fault);
                }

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
