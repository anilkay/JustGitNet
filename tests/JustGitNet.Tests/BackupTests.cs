using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Text;
using JustGitNet.Accounts;
using JustGitNet.Backup;
using JustGitNet.Data;
using JustGitNet.Git;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace JustGitNet.Tests;

public sealed class BackupTests(AppFixture app) : IClassFixture<AppFixture>, IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("justgitnet-backup-").FullName;

    public void Dispose() => TestFiles.DeleteFolder(_folder);

    private static BackupService ServiceFor(string dataPath)
    {
        var options = Options.Create(new AppOptions { DataPath = dataPath });
        return new BackupService(options, new GitRunner(options, NullLogger<GitRunner>.Instance), TimeProvider.System);
    }

    private async Task<(byte[] Data, BackupManifest Manifest)> BackUpAsync(AppFixture? from = null)
    {
        var data = new MemoryStream();
        var manifest = await ServiceFor((from ?? app).DataPath).WriteAsync(data);
        return (data.ToArray(), manifest);
    }

    private string NewFolder() => Path.Combine(_folder, Guid.NewGuid().ToString("N"));

    private static async Task<string> GitAsync(string repoPath, params string[] args)
    {
        var options = Options.Create(new AppOptions());
        var result = await new GitRunner(options, NullLogger<GitRunner>.Instance).RunAsync(["--git-dir", repoPath, .. args]);
        Assert.True(result.ExitCode == 0, result.Error);
        return result.Output;
    }

    private static void AssertNothingThere(string dataPath)
    {
        Assert.False(File.Exists(Path.Combine(dataPath, "app.db")));
        Assert.True(!Directory.Exists(Path.Combine(dataPath, "repos")) || Directory.GetFileSystemEntries(Path.Combine(dataPath, "repos")).Length == 0);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(dataPath, "tmp")));
    }

    /// <summary>A repository with everything a repository can have.</summary>
    private async Task<(Repository Repo, User Owner)> AddFullRepoAsync(string owner)
    {
        var user = await app.AddUserAsync(owner);
        var repo = await app.AddRepoAsync(user, "proje");
        using var git = new GitClient(app.BaseAddress, owner, app.TokenOf(owner));
        var work = await git.CloneAsync(owner, "proje");
        await File.WriteAllTextAsync(Path.Combine(work, "a.txt"), "bir\n");
        await git.DoAsync(work, "add", ".");
        await git.DoAsync(work, "commit", "-qm", "bir");
        await git.DoAsync(work, "branch", "iş/ğüş");
        await git.DoAsync(work, "tag", "v1");
        await git.DoAsync(work, "tag", "-a", "v2", "-m", "iki");
        await git.DoAsync(work, "tag", "agac", "HEAD^{tree}");
        await git.DoAsync(work, "tag", "dosya", "HEAD:a.txt");
        await git.DoAsync(work, "push", "-q", "origin", "main", "iş/ğüş", "--tags", "main:refs/notes/x");

        // A force push, which can be undone, leaves a hidden ref.
        await git.DoAsync(work, "commit", "-q", "--amend", "-m", "iki");
        await git.DoAsync(work, "push", "-q", "--force", "origin", "main");
        Assert.Contains("refs/justgitnet/", await GitAsync(app.PathOf(repo), "for-each-ref"));
        await GitAsync(app.PathOf(repo), "symbolic-ref", "HEAD", "refs/heads/iş/ğüş");
        return (repo, user);
    }

    [Fact]
    public async Task A_restored_backup_is_the_same_server()
    {
        var (repo, owner) = await AddFullRepoAsync("esas");
        var empty = await app.AddRepoAsync(owner, "bos");
        var reader = await app.AddUserAsync("okuyan");
        await app.GrantAsync(repo, reader, AccessLevel.Read);
        await app.AddRuleAsync(repo, "main", (reader, false));

        var (data, manifest) = await BackUpAsync();
        Assert.Equal(BackupState.Empty, manifest.Repositories.Single(r => r.Id == empty.Id).State);
        Assert.Equal("esas/proje", manifest.Repositories.Single(r => r.Id == repo.Id).Name);

        var target = NewFolder();
        await ServiceFor(target).RestoreAsync(new MemoryStream(data));
        var copy = new AppFixture { DataPath = target };
        await copy.InitializeAsync();
        try
        {
            Assert.Equal(await GitAsync(app.PathOf(repo), "show-ref", "--head"), await GitAsync(copy.PathOf(repo), "show-ref", "--head"));
            Assert.Equal("refs/heads/iş/ğüş", (await GitAsync(copy.PathOf(repo), "symbolic-ref", "HEAD")).Trim());
            await copy.AssertIntactAsync(repo);
            await copy.AssertIntactAsync(empty);

            // The password, the token, the permissions and the rules work as before.
            using var browser = await WebClient.LoggedInAsync(copy, "okuyan");
            Assert.Contains("bir", await browser.GetTextAsync("/esas/proje"));
            Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/esas/bos")).StatusCode);
            using var git = new GitClient(copy.BaseAddress, "esas", app.TokenOf("esas"));
            var work = await git.CloneAsync("esas", "proje");
            await git.DoAsync(work, "commit", "-q", "--allow-empty", "-m", "sonra");
            await git.DoAsync(work, "push", "-q", "origin", "HEAD:refs/heads/yeni");
            Assert.Equal(1, await copy.WithServiceAsync((AppDbContext db) => db.BranchRules.CountAsync()));
            Assert.Equal("wal", await copy.WithServiceAsync((AppDbContext db) => db.Database.SqlQueryRaw<string>("SELECT journal_mode AS Value FROM pragma_journal_mode").SingleAsync()));
        }
        finally
        {
            await copy.DisposeAsync();
        }
    }

    [Fact]
    public async Task The_file_needs_only_git_and_has_no_session_keys()
    {
        var (repo, _) = await AddFullRepoAsync("arsiv");
        var (data, _) = await BackUpAsync();
        var names = new List<string>();
        var bundle = Path.Combine(_folder, "x.bundle");
        await using (var tar = new TarReader(new GZipStream(new MemoryStream(data), CompressionMode.Decompress)))
        {
            while (await tar.GetNextEntryAsync() is { } entry)
            {
                names.Add(entry.Name);
                if (entry.Name == $"repos/{repo.Id}.bundle")
                {
                    await entry.ExtractToFileAsync(bundle, overwrite: false);
                }
            }
        }

        Assert.All(names, name => Assert.Matches(@"^(repos/\d+\.bundle|app\.db|manifest\.json)$", name));
        Assert.Equal(["app.db", "manifest.json"], names[^2..]);
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(app.DataPath, "keys")));

        using var git = new GitClient(app.BaseAddress, "arsiv", app.TokenOf("arsiv"));
        await git.DoAsync(_folder, "clone", "-q", "-b", "main", bundle, "cikan");
        Assert.True(File.Exists(Path.Combine(_folder, "cikan", "a.txt")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(app.DataPath, "tmp")));
    }

    [Fact]
    public async Task Work_goes_on_during_a_backup()
    {
        var user = await app.AddUserAsync("calisan");
        var repo = await app.AddRepoAsync(user, "canli");
        using var git = new GitClient(app.BaseAddress, "calisan", app.TokenOf("calisan"));
        var work = await git.CloneAsync("calisan", "canli");
        await git.DoAsync(work, "commit", "-q", "--allow-empty", "-m", "0");
        await git.DoAsync(work, "push", "-q", "origin", "main");

        using var stop = new CancellationTokenSource();
        var pushing = Task.Run(async () =>
        {
            for (var i = 1; !stop.IsCancellationRequested; i++)
            {
                await git.DoAsync(work, "commit", "-q", "--allow-empty", "-m", $"{i}");
                await git.DoAsync(work, "push", "-q", "--force", "origin", "main", $"main:b{i % 3}");
                var (_, gone) = (await app.WithServiceAsync((Repos.RepoService r) => r.CreateAsync(user, $"gecici{i}")), i);
                await app.WithServiceAsync((Repos.RepoService r) => r.DeleteAsync(user, gone > 0 ? FindId($"gecici{i}") : 0, $"calisan/gecici{i}"));
            }
        });
        try
        {
            for (var i = 0; i < 4; i++)
            {
                var (data, manifest) = await BackUpAsync();
                Assert.DoesNotContain(manifest.Repositories, r => r.State == BackupState.Failed);
                var target = NewFolder();
                await ServiceFor(target).RestoreAsync(new MemoryStream(data));
                await GitAsync(Path.Combine(target, "repos", $"{repo.Id}.git"), "fsck", "--full", "--strict");
                Assert.NotEmpty(await GitAsync(Path.Combine(target, "repos", $"{repo.Id}.git"), "rev-parse", "main"));
            }
        }
        finally
        {
            await stop.CancelAsync();
            await pushing;
        }

        int FindId(string name) => app.WithServiceAsync((AppDbContext db) => db.Repositories.Where(r => r.Name == name).Select(r => r.Id).SingleAsync()).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task A_restore_never_overwrites()
    {
        var (data, _) = await BackUpAsync();
        var before = await app.WithServiceAsync((AppDbContext db) => db.Users.CountAsync());
        await Assert.ThrowsAsync<BackupException>(() => ServiceFor(app.DataPath).RestoreAsync(new MemoryStream(data)));
        Assert.Equal(before, await app.WithServiceAsync((AppDbContext db) => db.Users.CountAsync()));

        // A folder without a database may still hold repositories.
        var target = NewFolder();
        var kept = Path.Combine(target, "repos", "1.git", "HEAD");
        Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
        await File.WriteAllTextAsync(kept, "x");
        await Assert.ThrowsAsync<BackupException>(() => ServiceFor(target).RestoreAsync(new MemoryStream(data)));
        Assert.Equal("x", await File.ReadAllTextAsync(kept));
    }

    [Fact]
    public async Task What_cannot_be_put_in_place_leaves_the_folder_empty()
    {
        await AddFullRepoAsync("yarimyedek");
        var (data, _) = await BackUpAsync();
        var target = NewFolder();

        // Nothing can take the place of a folder that is not empty.
        Directory.CreateDirectory(Path.Combine(target, "app.db", "x"));
        await Assert.ThrowsAnyAsync<Exception>(() => ServiceFor(target).RestoreAsync(new MemoryStream(data)));
        Directory.Delete(Path.Combine(target, "app.db"), recursive: true);
        AssertNothingThere(target);
        await ServiceFor(target).RestoreAsync(new MemoryStream(data));
        Assert.True(File.Exists(Path.Combine(target, "app.db")));
    }

    [Fact]
    public async Task What_an_ended_restore_left_is_deleted_later()
    {
        await AddFullRepoAsync("eskiyedek");
        var (data, _) = await BackUpAsync();
        var target = NewFolder();
        var (old, young) = (Path.Combine(target, "tmp", "restore-1"), Path.Combine(target, "tmp", "restore-2"));
        Directory.CreateDirectory(old);
        Directory.CreateDirectory(young);
        Directory.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));
        await ServiceFor(target).RestoreAsync(new MemoryStream(data));
        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(young));
    }

    [Fact]
    public async Task A_file_larger_than_the_disk_is_refused_at_once()
    {
        // A header is enough to claim any size.
        var header = new byte[512];
        "app.db"u8.CopyTo(header);
        "0000600\0"u8.CopyTo(header.AsSpan(100));
        header[124] = 0x80;
        header[129] = 1;
        "00000000000\0"u8.CopyTo(header.AsSpan(136));
        header[156] = (byte)'0';
        "ustar\0"u8.CopyTo(header.AsSpan(257));
        "00"u8.CopyTo(header.AsSpan(263));
        header.AsSpan(148, 8).Fill((byte)' ');
        Encoding.ASCII.GetBytes(Convert.ToString(header.Sum(b => (int)b), 8).PadLeft(6, '0') + "\0 ").CopyTo(header, 148);
        var data = new MemoryStream();
        await using (var gzip = new GZipStream(data, CompressionLevel.Fastest, leaveOpen: true))
        {
            await gzip.WriteAsync(header);
            await gzip.WriteAsync(new byte[4096]);
        }

        var target = NewFolder();
        var error = await Assert.ThrowsAsync<BackupException>(() => ServiceFor(target).RestoreAsync(new MemoryStream(data.ToArray())));
        Assert.Contains("yer yok", error.Message);
        AssertNothingThere(target);
    }

    [Fact]
    public async Task A_list_without_end_is_refused()
    {
        await AddFullRepoAsync("uzunliste");
        var (data, _) = await BackUpAsync();
        var swollen = await RepackAsync(data, _ => true, (name, content) => name == "manifest.json" ? [.. content, .. Enumerable.Repeat((byte)' ', 70_000_000)] : content);
        var target = NewFolder();
        await Assert.ThrowsAsync<BackupException>(() => ServiceFor(target).RestoreAsync(new MemoryStream(swollen)));
        AssertNothingThere(target);
    }

    [Fact]
    public async Task A_backup_without_its_last_bytes_restores_nothing()
    {
        // All files are complete then, but the checksum that would tell so is not.
        var (data, _) = await BackUpAsync();
        for (var missing = 1; missing <= 12; missing++)
        {
            var target = NewFolder();
            var error = await Record.ExceptionAsync(() => ServiceFor(target).RestoreAsync(new MemoryStream(data[..^missing])));
            Assert.True(error is BackupException, $"{missing} missing: {error?.ToString() ?? "not noticed"}");
            AssertNothingThere(target);
        }

        Assert.IsType<BackupException>(await Record.ExceptionAsync(() => ServiceFor(NewFolder()).RestoreAsync(new MemoryStream([.. data, 1]))));
    }

    [Fact]
    public async Task A_damaged_backup_restores_nothing()
    {
        await AddFullRepoAsync("hasar");
        var (data, _) = await BackUpAsync();
        var random = new Random(25);
        var damaged = Enumerable.Range(1, 12).Select(i => data[..(data.Length * i / 13)]).ToList();
        damaged.AddRange(Enumerable.Range(0, 12).Select(_ =>
        {
            var copy = data.ToArray();
            copy[random.Next(20, copy.Length)] ^= (byte)(1 << random.Next(8));
            return copy;
        }));
        damaged.AddRange([[], "merhaba"u8.ToArray(), data[..^1], data[..^9]]);
        var refused = 0;
        for (var i = 0; i < damaged.Count; i++)
        {
            var target = NewFolder();
            var error = await Record.ExceptionAsync(() => ServiceFor(target).RestoreAsync(new MemoryStream(damaged[i])));
            if (error is null)
            {
                // Some bits mean nothing to gzip. Then nothing may be different.
                Assert.True(Unzip(damaged[i]).AsSpan().SequenceEqual(Unzip(data)), $"{i} of {damaged.Count} was not noticed");
                continue;
            }

            refused++;
            Assert.True(error is BackupException, $"{i} of {damaged.Count}: {error}");
            AssertNothingThere(target);
        }

        Assert.True(refused >= damaged.Count - 5, $"{refused} of {damaged.Count}");

        static byte[] Unzip(byte[] data)
        {
            var result = new MemoryStream();
            using var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
            gzip.CopyTo(result);
            return result.ToArray();
        }
    }

    /// <summary>A backup made of other parts than a real one.</summary>
    private static async Task<byte[]> RepackAsync(byte[] data, Func<string, bool> keep, Func<string, byte[], byte[]>? change = null, params TarEntry[] more)
    {
        var result = new MemoryStream();
        await using (var gzip = new GZipStream(result, CompressionLevel.Fastest, leaveOpen: true))
        await using (var to = new TarWriter(gzip))
        await using (var from = new TarReader(new GZipStream(new MemoryStream(data), CompressionMode.Decompress)))
        {
            foreach (var entry in more)
            {
                await to.WriteEntryAsync(entry);
            }

            while (await from.GetNextEntryAsync(copyData: true) is { } entry)
            {
                if (keep(entry.Name))
                {
                    var content = new MemoryStream();
                    await entry.DataStream!.CopyToAsync(content);
                    await to.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, entry.Name)
                    {
                        DataStream = new MemoryStream(change?.Invoke(entry.Name, content.ToArray()) ?? content.ToArray()),
                    });
                }
            }
        }

        return result.ToArray();
    }

    [Fact]
    public async Task A_file_that_is_no_backup_writes_nowhere_else()
    {
        await AddFullRepoAsync("sahte");
        var (data, _) = await BackUpAsync();
        await ServiceFor(NewFolder()).RestoreAsync(new MemoryStream(await RepackAsync(data, _ => true)));

        TarEntry Entry(string name) => new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream("x"u8.ToArray()) };
        TarEntry Link(string name, TarEntryType type) => new PaxTarEntry(type, name) { LinkName = "../../kacak" };
        TarEntry[] foreign =
        [
            Entry("../kacak"), Entry("/kacak"), Entry("repos/../../kacak"), Entry("C:\\kacak"), Entry("repos/1.git/hooks/post-receive"), Entry("repos/1.bundle\n"),
            Entry("app.db"), Entry("keys/x.xml"), Link("app.db", TarEntryType.SymbolicLink), Link("repos/1.bundle", TarEntryType.SymbolicLink), Link("app.db", TarEntryType.HardLink),
        ];
        foreach (var entry in foreign)
        {
            var target = NewFolder();
            var bad = await RepackAsync(data, _ => true, null, entry);
            await Assert.ThrowsAsync<BackupException>(() => ServiceFor(target).RestoreAsync(new MemoryStream(bad)));
            AssertNothingThere(target);
        }

        Assert.Empty(Directory.GetFileSystemEntries(_folder, "kacak", SearchOption.AllDirectories));

        foreach (var missing in new[] { "manifest.json", "app.db", "repos/" })
        {
            var bad = await RepackAsync(data, name => !name.StartsWith(missing, StringComparison.Ordinal));
            await Assert.ThrowsAsync<BackupException>(() => ServiceFor(NewFolder()).RestoreAsync(new MemoryStream(bad)));
        }

        foreach (var (from, to) in new[] { ("\"refs/heads/", "\"--x/"), ("\"id\": ", "\"id\": 9"), ("\"repositories\"", "\"r\""), ("{", "[") })
        {
            var bad = await RepackAsync(data, _ => true, (name, text) => name == "manifest.json" ? Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(text).Replace(from, to)) : text);
            await Assert.ThrowsAsync<BackupException>(() => ServiceFor(NewFolder()).RestoreAsync(new MemoryStream(bad)));
        }
    }

    [Fact]
    public async Task A_backup_from_a_newer_version_says_so()
    {
        var (data, _) = await BackUpAsync();
        var format = await RepackAsync(data, _ => true, (name, text) => name == "manifest.json" ? Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(text).Replace("\"format\": 1", "\"format\": 2")) : text);
        var error = await Assert.ThrowsAsync<BackupException>(() => ServiceFor(NewFolder()).RestoreAsync(new MemoryStream(format)));
        Assert.Contains("daha yeni", error.Message);

        var tables = await RepackAsync(data, _ => true, (name, content) =>
        {
            if (name != "app.db")
            {
                return content;
            }

            var file = Path.Combine(_folder, "yeni.db");
            File.WriteAllBytes(file, content);
            using (var database = new SqliteConnection($"Data Source={file};Pooling=False"))
            {
                database.Open();
                using var command = database.CreateCommand();
                command.CommandText = "INSERT INTO __EFMigrationsHistory VALUES ('29990101000000_Gelecek', '99.0')";
                command.ExecuteNonQuery();
            }

            return File.ReadAllBytes(file);
        });
        error = await Assert.ThrowsAsync<BackupException>(() => ServiceFor(NewFolder()).RestoreAsync(new MemoryStream(tables)));
        Assert.Contains("daha yeni", error.Message);
    }

    [Fact]
    public async Task One_broken_repository_does_not_keep_the_others_out()
    {
        var other = new AppFixture();
        await other.InitializeAsync();
        try
        {
            var user = await other.AddUserAsync("ali");
            var broken = await other.AddRepoAsync(user, "kirik");
            var healthy = await other.AddRepoAsync(user, "saglam");
            using (var git = new GitClient(other.BaseAddress, "ali", other.TokenOf("ali")))
            {
                foreach (var name in new[] { "kirik", "saglam" })
                {
                    var work = await git.CloneAsync("ali", name);
                    await git.DoAsync(work, "commit", "-q", "--allow-empty", "-m", "x");
                    await git.DoAsync(work, "push", "-q", "origin", "main");
                }
            }

            TestFiles.DeleteFolder(Path.Combine(other.PathOf(broken), "objects"));
            Directory.CreateDirectory(Path.Combine(other.PathOf(broken), "objects"));

            var file = Path.Combine(_folder, "yedek.tar.gz");
            var messages = new StringWriter();
            Assert.Equal(1, await BackupCommands.RunAsync(["admin", "backup", file], other.Services, () => Stream.Null, () => null, messages));
            Assert.Contains("ali/kirik okunamadı", messages.ToString());

            var target = NewFolder();
            var manifest = await ServiceFor(target).RestoreAsync(File.OpenRead(file).ReadAll());
            Assert.Equal([BackupState.Failed, BackupState.Saved], manifest.Repositories.Select(r => r.State));
            Assert.NotEmpty(await GitAsync(Path.Combine(target, "repos", $"{healthy.Id}.git"), "rev-parse", "main"));
            Assert.Empty(await GitAsync(Path.Combine(target, "repos", $"{broken.Id}.git"), "for-each-ref"));

            // It is there already, and stays.
            var length = new FileInfo(file).Length;
            Assert.Equal(1, await BackupCommands.RunAsync(["admin", "backup", file], other.Services, () => Stream.Null, () => null, messages));
            Assert.Equal(length, new FileInfo(file).Length);
            Assert.False(File.Exists(file + ".part"));
        }
        finally
        {
            await other.DisposeAsync();
        }
    }

    [Fact]
    public async Task The_commands_work_through_a_pipe()
    {
        await AddFullRepoAsync("boru");
        var (exitCode, data, messages) = await RunAsync(app.DataPath, [], "admin", "backup", "-");
        Assert.True(exitCode == 0, messages);
        Assert.Contains("Yedek alındı", messages);

        var target = NewFolder();
        (exitCode, var output, messages) = await RunAsync(target, data, "admin", "restore", "-");
        Assert.True(exitCode == 0, messages);
        Assert.Empty(output);
        Assert.Contains("Geri yüklendi", messages);
        Assert.True(File.Exists(Path.Combine(target, "app.db")));

        (exitCode, _, messages) = await RunAsync(target, data, "admin", "restore", "-");
        Assert.Equal(1, exitCode);
        Assert.Contains("boş değil", messages);

        // The wrong folder must not become a new, empty server with an empty backup.
        var wrong = NewFolder();
        (exitCode, output, messages) = await RunAsync(wrong, [], "admin", "backup", "-");
        Assert.Equal(1, exitCode);
        Assert.Empty(output);
        Assert.False(Directory.Exists(wrong), messages);
    }

    private static async Task<(int ExitCode, byte[] Output, string Messages)> RunAsync(string dataPath, byte[] input, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet", [typeof(AdminCommands).Assembly.Location, .. args])
        {
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.Environment["JustGitNet__DataPath"] = dataPath;
        using var process = Process.Start(start)!;
        var output = new MemoryStream();
        var reading = process.StandardOutput.BaseStream.CopyToAsync(output);
        var messages = process.StandardError.ReadToEndAsync();
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(input);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // It did not want to read all of it.
        }

        await reading;
        await process.WaitForExitAsync();
        return (process.ExitCode, output.ToArray(), await messages);
    }
}

internal static class StreamExtensions
{
    public static MemoryStream ReadAll(this Stream stream)
    {
        using (stream)
        {
            var copy = new MemoryStream();
            stream.CopyTo(copy);
            copy.Position = 0;
            return copy;
        }
    }
}
