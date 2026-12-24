using Microsoft.Extensions.Options;

namespace JustGitNet.Backup;

/// <summary>"admin backup" and "admin restore". The backup may go to the standard output, so messages go to the error output.</summary>
public static class BackupCommands
{
    public static bool Handles(string[] args) => args is ["admin", "backup" or "restore", _];

    public static async Task<int> RunAsync(string[] args, IServiceProvider services, Func<Stream> openInput, Func<Stream?> openOutput, TextWriter messages)
    {
        messages.WriteLine($"Veri klasörü: {services.GetRequiredService<IOptions<AppOptions>>().Value.DataPath}");
        var backups = services.GetRequiredService<BackupService>();
        try
        {
            return args[1] == "backup" ? await BackUpAsync(args[2], backups, openOutput, messages) : await RestoreAsync(args[2], backups, services, openInput, messages);
        }
        catch (Exception error) when (error is BackupException or IOException or UnauthorizedAccessException)
        {
            messages.WriteLine(error.Message);
            return 1;
        }
    }

    private static async Task<int> BackUpAsync(string file, BackupService backups, Func<Stream?> openOutput, TextWriter messages)
    {
        BackupManifest manifest;
        if (file == "-")
        {
            await using var output = openOutput();
            if (output is null)
            {
                messages.WriteLine("Yedek ekrana yazılamaz. Bir dosyaya yönlendirin: ... admin backup - > yedek.tar.gz");
                return 1;
            }

            manifest = await backups.WriteAsync(output);
        }
        else
        {
            if (File.Exists(file))
            {
                messages.WriteLine($"Bu dosya zaten var, üzerine yazılmadı: {file}");
                return 1;
            }

            // It gets its name when it is complete, and only its owner may read it.
            var part = file + ".part";
            var open = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                open.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            try
            {
                await using (var output = new FileStream(part, open))
                {
                    manifest = await backups.WriteAsync(output);
                }

                File.Move(part, file);
            }
            catch
            {
                File.Delete(part);
                throw;
            }
        }

        var failed = manifest.Repositories.Where(repo => repo.State == BackupState.Failed).ToList();
        messages.WriteLine($"Yedek alındı: {manifest.Repositories.Count - failed.Count} repo.");
        foreach (var repo in failed)
        {
            messages.WriteLine($"DİKKAT: {repo.Name} okunamadı ve yedekte yok (repos/{repo.Id}.git).");
        }

        return failed.Count == 0 ? 0 : 1;
    }

    private static async Task<int> RestoreAsync(string file, BackupService backups, IServiceProvider services, Func<Stream> openInput, TextWriter messages)
    {
        BackupManifest manifest;
        await using (var input = file == "-" ? openInput() : File.OpenRead(file))
        {
            manifest = await backups.RestoreAsync(input);
        }

        // An older backup gets today's tables.
        await Startup.InitializeAsync(services);
        messages.WriteLine($"Geri yüklendi: {manifest.CreatedAt:yyyy-MM-dd HH:mm} UTC tarihli yedek, {manifest.Repositories.Count(repo => repo.State != BackupState.Failed)} repo.");
        foreach (var repo in manifest.Repositories.Where(repo => repo.State == BackupState.Failed))
        {
            messages.WriteLine($"DİKKAT: {repo.Name} yedekte yoktu, boş olarak oluşturuldu.");
        }

        return 0;
    }
}
