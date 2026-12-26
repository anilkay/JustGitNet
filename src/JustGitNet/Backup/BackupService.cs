using System.Formats.Tar;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using JustGitNet.Git;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace JustGitNet.Backup;

/// <summary>
/// Writes everything that must not be lost into one file, while the application goes on working, and makes a data folder from
/// such a file. The file is a tar.gz with a copy of the database and a git bundle of each repository. A bundle can be cloned with git
/// alone. The keys of the web sessions stay out: with them, whoever finds a backup could make a session of their own.
/// </summary>
public sealed partial class BackupService(IOptions<AppOptions> options, GitRunner git, TimeProvider time)
{
    private const string DatabaseName = "app.db";
    private const int Attempts = 3;

    // It is read into memory. A real one has about a hundred bytes for each repository.
    private const long MaxManifestLength = 64 * 1024 * 1024;

    private readonly AppOptions _options = options.Value;

    // On the same disk as the data, because a repository may not fit elsewhere.
    private string TempPath => Path.Combine(_options.DataPath, "tmp");

    // ---- Writing ----

    public async Task<BackupManifest> WriteAsync(Stream output, CancellationToken ct = default)
    {
        if (!File.Exists(_options.DatabasePath))
        {
            throw new BackupException("Bu klasörde yedeklenecek veri yok.");
        }

        await DeleteLeftoversAsync();
        var folder = Directory.CreateDirectory(Path.Combine(TempPath, $"backup-{Guid.NewGuid():N}")).FullName;
        try
        {
            // The database comes first: whatever it names has its folder already, and what is newer is simply not in this backup.
            var copy = Path.Combine(folder, DatabaseName);
            await using (var live = await OpenAsync(_options.DatabasePath, SqliteOpenMode.ReadWrite, ct))
            {
                await ExecuteAsync(live, "VACUUM INTO $path", ct, ("$path", copy));
            }

            var repos = new List<BackupRepo>();
            await using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
            await using (var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
            {
                foreach (var (id, name) in await ListReposAsync(copy, ct))
                {
                    var bundle = Path.Combine(folder, $"{id}.bundle");
                    if (await SaveRepoAsync(id, name, bundle, ct) is not { } repo)
                    {
                        // It was deleted a moment ago.
                        await using var database = await OpenAsync(copy, SqliteOpenMode.ReadWrite, ct);
                        await ExecuteAsync(database, "DELETE FROM Repositories WHERE Id = $id", ct, ("$id", id));
                        continue;
                    }

                    repos.Add(repo);
                    if (repo.State == BackupState.Saved)
                    {
                        await AddAsync(tar, BundleName(id), bundle, ct);
                    }

                    File.Delete(bundle);
                }

                await AddAsync(tar, DatabaseName, copy, ct);
                var manifest = new BackupManifest(BackupManifest.CurrentFormat, time.GetUtcNow(), repos);
                var text = Path.Combine(folder, BackupManifest.FileName);
                await File.WriteAllTextAsync(text, JsonSerializer.Serialize(manifest, BackupManifest.Json), ct);
                await AddAsync(tar, BackupManifest.FileName, text, ct);
                return manifest;
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Null if the repository no longer exists.</summary>
    private async Task<BackupRepo?> SaveRepoAsync(int id, string name, string bundle, CancellationToken ct)
    {
        var path = Path.Combine(_options.ReposPath, $"{id}.git");
        for (var attempt = 1; ; attempt++)
        {
            var head = await git.RunAsync(["--git-dir", path, "symbolic-ref", "HEAD"], ct);
            var before = await ListRefsAsync(path, ct);
            if (head.ExitCode == 0 && before is { Count: 0 })
            {
                return new BackupRepo(id, name, head.Output.Trim(), 0, BackupState.Empty);
            }

            if (head.ExitCode == 0 && before is not null)
            {
                var made = await git.RunAsync(["--git-dir", path, "bundle", "create", "--quiet", bundle, "--all"], ct);
                if (made.ExitCode == 0 && await ListHeadsAsync(bundle, ct) is { } saved
                    && (saved.SetEquals(before) || (await ListRefsAsync(path, ct) is { } after && !after.SetEquals(before) && saved.Count > 0)))
                {
                    // What was pushed meanwhile may or may not be in it. Either is a state the repository was in.
                    return new BackupRepo(id, name, head.Output.Trim(), saved.Count, BackupState.Saved);
                }
            }

            if (!Directory.Exists(path) && !await IsInDatabaseAsync(id, ct))
            {
                return null;
            }

            // A push or git's own maintenance may have come between.
            if (attempt == Attempts)
            {
                return new BackupRepo(id, name, "refs/heads/main", 0, BackupState.Failed);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), ct);
        }
    }

    private async Task<bool> IsInDatabaseAsync(int id, CancellationToken ct) =>
        (await ListReposAsync(_options.DatabasePath, ct)).Any(repo => repo.Id == id);

    private static async Task AddAsync(TarWriter tar, string name, string file, CancellationToken ct)
    {
        await using var data = File.OpenRead(file);
        await tar.WriteEntryAsync(
            new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = data, Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite }, ct);
    }

    /// <summary>What a backup or a restore leaves behind that was killed.</summary>
    private async Task DeleteLeftoversAsync()
    {
        var temp = new DirectoryInfo(Directory.CreateDirectory(TempPath).FullName);
        foreach (var folder in temp.GetDirectories("backup-*").Concat(temp.GetDirectories("restore-*")))
        {
            if (folder.LastWriteTimeUtc < time.GetUtcNow().UtcDateTime.AddDays(-1))
            {
                await GitFolder.DeleteAsync(folder.FullName, NullLogger.Instance);
            }
        }
    }

    // ---- Reading ----

    /// <summary>Fills an empty data folder. Until everything has been checked, nothing is where the application would find it.</summary>
    public async Task<BackupManifest> RestoreAsync(Stream input, CancellationToken ct = default)
    {
        if (File.Exists(_options.DatabasePath) || (Directory.Exists(_options.ReposPath) && Directory.EnumerateFileSystemEntries(_options.ReposPath).Any()))
        {
            throw new BackupException("Veri klasörü boş değil. Geri yükleme yalnızca boş bir klasöre yapılır, var olan verinin üzerine yazmaz.");
        }

        DataFolder.Prepare(_options.DataPath);
        await DeleteLeftoversAsync();
        var folder = Directory.CreateDirectory(Path.Combine(TempPath, $"restore-{Guid.NewGuid():N}")).FullName;
        try
        {
            await UnpackAsync(input, folder, ct);
            var manifest = await ReadManifestAsync(folder, ct);
            var database = Path.Combine(folder, DatabaseName);
            try
            {
                await CheckDatabaseAsync(database, manifest, ct);
            }
            catch (Exception error) when (error is InvalidCastException or InvalidOperationException or FormatException or OverflowException or IndexOutOfRangeException)
            {
                // The tables are there, but not what belongs in them.
                throw Broken(error);
            }

            foreach (var repo in manifest.Repositories)
            {
                await RestoreRepoAsync(repo, folder, ct);
            }

            var ready = Directory.CreateDirectory(Path.Combine(folder, "repos")).FullName;
            foreach (var repo in manifest.Repositories)
            {
                Directory.Move(Path.Combine(folder, $"{repo.Id}.git"), Path.Combine(ready, $"{repo.Id}.git"));
            }

            PutInPlace(ready, database);
            return manifest;
        }
        catch (Exception error) when (error is SqliteException or JsonException)
        {
            throw Broken(error);
        }
        finally
        {
            await GitFolder.DeleteAsync(folder, NullLogger.Instance);
        }
    }

    /// <summary>All or nothing: repositories without a database would keep the next attempt from an empty folder.</summary>
    private void PutInPlace(string repos, string database)
    {
        if (Directory.Exists(_options.ReposPath))
        {
            // It is empty, or this would not have begun.
            Directory.Delete(_options.ReposPath);
        }

        Directory.Move(repos, _options.ReposPath);
        try
        {
            File.Move(database, _options.DatabasePath);
        }
        catch
        {
            Directory.Move(_options.ReposPath, repos);
            throw;
        }
    }

    private static BackupException Broken(Exception? inner = null) => new("Yedek dosyası bozuk, eksik ya da bir JustGitNet yedeği değil. Hiçbir şey geri yüklenmedi.", inner);

    private static async Task UnpackAsync(Stream input, string folder, CancellationToken ct)
    {
        try
        {
            await using var file = new WatchedStream(input);
            await using var gzip = new GZipStream(file, CompressionMode.Decompress, leaveOpen: true);
            await using var content = new WatchedStream(gzip);
            await using var tar = new TarReader(content, leaveOpen: true);
            while (await tar.GetNextEntryAsync(cancellationToken: ct) is { } entry)
            {
                // Only the names a backup has, each of them once, so that no file can end up anywhere else.
                var path = Path.Combine(folder, Path.GetFileName(entry.Name));
                if (entry.EntryType != TarEntryType.RegularFile || !EntryPattern().IsMatch(entry.Name) || File.Exists(path))
                {
                    throw Broken();
                }

                if (entry.Name == BackupManifest.FileName && entry.Length > MaxManifestLength)
                {
                    throw Broken();
                }

                if (entry.Length > FreeSpace(folder))
                {
                    throw new BackupException("Diskte yeterli yer yok. Hiçbir şey geri yüklenmedi.");
                }

                await using var target = new FileStream(path, FileMode.CreateNew);
                if (entry.DataStream is { } data)
                {
                    await data.CopyToAsync(target, ct);
                }

                if (target.Length != entry.Length)
                {
                    throw Broken();
                }
            }

            // The checksum is at the very end, and after it the length. GZipStream does not mind if they are missing.
            await content.CopyToAsync(Stream.Null, ct);
            await file.CopyToAsync(Stream.Null, ct);
            if (file.LastFour != (uint)content.Count)
            {
                throw Broken();
            }
        }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException or FormatException or ArgumentException)
        {
            throw Broken(error);
        }
    }

    private static long FreeSpace(string folder)
    {
        try
        {
            return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A shared folder of another computer does not tell. Writing to it will.
            return long.MaxValue;
        }
    }

    private static async Task<BackupManifest> ReadManifestAsync(string folder, CancellationToken ct)
    {
        var file = Path.Combine(folder, BackupManifest.FileName);
        if (!File.Exists(file) || !File.Exists(Path.Combine(folder, DatabaseName)))
        {
            throw Broken();
        }

        var manifest = JsonSerializer.Deserialize<BackupManifest>(await File.ReadAllTextAsync(file, ct), BackupManifest.Json);
        if (manifest is { Format: > BackupManifest.CurrentFormat })
        {
            throw TooNew();
        }

        return manifest is { Format: > 0, Repositories: not null } && manifest.Repositories.All(repo => repo is { Id: > 0, Head: not null }) ? manifest : throw Broken();
    }

    private static BackupException TooNew() => new("Bu yedek daha yeni bir JustGitNet sürümüyle alınmış. Önce uygulamayı güncelleyin.");

    private static async Task CheckDatabaseAsync(string path, BackupManifest manifest, CancellationToken ct)
    {
        await using var database = await OpenAsync(path, SqliteOpenMode.ReadWrite, ct);
        if (await ReadAsync(database, "PRAGMA integrity_check", ct) is not ["ok"])
        {
            throw Broken();
        }

        var known = typeof(BackupService).Assembly.GetTypes().Select(type => type.GetCustomAttribute<MigrationAttribute>()?.Id).ToHashSet();
        if ((await ReadAsync(database, "SELECT MigrationId FROM __EFMigrationsHistory", ct)).Any(id => !known.Contains(id)))
        {
            throw TooNew();
        }

        if (!(await ListReposAsync(path, ct)).Select(repo => repo.Id).Order().SequenceEqual(manifest.Repositories.Select(repo => repo.Id).Order()))
        {
            throw Broken();
        }

        // A copy does not keep this. Without it, readers and writers would wait for each other.
        await ReadAsync(database, "PRAGMA journal_mode = WAL", ct);
    }

    private async Task RestoreRepoAsync(BackupRepo repo, string folder, CancellationToken ct)
    {
        var path = Path.Combine(folder, $"{repo.Id}.git");
        await RunAsync(["init", "--quiet", "--bare", "--template=", "-b", "main", path], ct);
        if (!repo.Head.StartsWith("refs/heads/", StringComparison.Ordinal))
        {
            throw Broken();
        }

        await RunAsync(["--git-dir", path, "symbolic-ref", "HEAD", repo.Head], ct);
        if (repo.State != BackupState.Saved)
        {
            return;
        }

        var bundle = Path.Combine(folder, $"{repo.Id}.bundle");
        if (!File.Exists(bundle))
        {
            throw Broken();
        }

        // git checks here that nothing is missing. One pack is kept instead of many small files.
        await RunAsync(["--git-dir", path, "-c", "fetch.unpackLimit=1", "-c", "gc.auto=0", "-c", "maintenance.auto=false",
            "fetch", "--quiet", "--no-write-fetch-head", bundle, "+refs/*:refs/*"], ct);
        if (await ListRefsAsync(path, ct) is not { } refs || await ListHeadsAsync(bundle, ct) is not { } heads || !refs.SetEquals(heads) || refs.Count != repo.RefCount)
        {
            throw Broken();
        }

        File.Delete(bundle);
    }

    private async Task RunAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        var result = await git.RunAsync(args, ct);
        if (result.ExitCode != 0)
        {
            throw Broken(new InvalidOperationException(result.Error.Trim()));
        }
    }

    // ---- Both ----

    private static string BundleName(int id) => $"repos/{id}.bundle";

    /// <summary>"id name" of every ref; null if git cannot read the repository.</summary>
    private async Task<HashSet<string>?> ListRefsAsync(string path, CancellationToken ct) =>
        await git.RunAsync(["--git-dir", path, "for-each-ref", "--format=%(objectname) %(refname)"], ct) is { ExitCode: 0 } result ? Lines(result.Output) : null;

    private async Task<HashSet<string>?> ListHeadsAsync(string bundle, CancellationToken ct) =>
        await git.RunAsync(["bundle", "list-heads", bundle], ct) is { ExitCode: 0 } result
            ? Lines(result.Output).Where(line => !line.EndsWith(" HEAD", StringComparison.Ordinal)).ToHashSet() : null;

    private static HashSet<string> Lines(string output) => output.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet();

    private static async Task<List<(int Id, string Name)>> ListReposAsync(string path, CancellationToken ct)
    {
        await using var database = await OpenAsync(path, SqliteOpenMode.ReadWrite, ct);
        return (await ReadAsync(database,
            "SELECT r.Id || ' ' || u.Username || '/' || r.Name FROM Repositories r JOIN Users u ON u.Id = r.OwnerId ORDER BY r.Id", ct))
            .Select(line => line.Split(' ', 2)).Select(parts => (int.Parse(parts[0]), parts[1])).ToList();
    }

    private static async Task<SqliteConnection> OpenAsync(string path, SqliteOpenMode mode, CancellationToken ct)
    {
        // Without a pool, so that nothing holds the file open afterwards.
        var database = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false, ForeignKeys = true }.ToString());
        await database.OpenAsync(ct);
        return database;
    }

    private static async Task ExecuteAsync(SqliteConnection database, string sql, CancellationToken ct, params (string Name, object Value)[] values)
    {
        await using var command = database.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<List<string>> ReadAsync(SqliteConnection database, string sql, CancellationToken ct)
    {
        await using var command = database.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var lines = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            lines.Add(reader.GetString(0));
        }

        return lines;
    }

    [GeneratedRegex(@"^(?:manifest\.json|app\.db|repos/[1-9][0-9]{0,9}\.bundle)\z")]
    private static partial Regex EntryPattern();
}
