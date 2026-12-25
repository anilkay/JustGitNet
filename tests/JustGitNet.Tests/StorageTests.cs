using System.Net;
using JustGitNet.Data;
using JustGitNet.Repos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

public class StorageTests(AppFixture app) : IClassFixture<AppFixture>, IAsyncLifetime
{
    private User _admin = null!;
    private Repository _repo = null!;
    private GitClient _git = null!;
    private WebClient _web = null!;
    private string _work = "";

    private StorageService Storage => app.Services.GetRequiredService<StorageService>();

    public async Task InitializeAsync()
    {
        _admin = await app.AddUserAsync("d" + Guid.NewGuid().ToString("N")[..8], admin: true);
        _repo = await app.AddRepoAsync(_admin, "proje");
        _git = new GitClient(app.BaseAddress, _admin.Username, app.TokenOf(_admin.Username));
        _web = await WebClient.LoggedInAsync(app, _admin.Username);
        _work = await _git.CloneAsync(_admin.Username, "proje");
        for (var i = 0; i < 3; i++)
        {
            await _git.CommitAsync(_work, "a.txt", new string('x', 5000) + i, $"commit {i}");
            await _git.DoAsync(_work, "push", "--quiet", "origin", "main");
        }
    }

    public Task DisposeAsync()
    {
        _git.Dispose();
        _web.Dispose();
        return Task.CompletedTask;
    }

    private Task<DateTimeOffset?> MaintainedAsync() =>
        app.WithServiceAsync((AppDbContext db) => db.Repositories.Where(r => r.Id == _repo.Id).Select(r => r.MaintainedAt).SingleAsync());

    private Task<int> ChangeAsync(DateTimeOffset created, DateTimeOffset? maintained) => app.WithServiceAsync((AppDbContext db) =>
        db.Repositories.Where(r => r.Id == _repo.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.CreatedAt, created).SetProperty(r => r.MaintainedAt, maintained)));

    private async Task<int> LooseAsync() =>
        int.Parse((await _git.DoAsync(_work, "--git-dir", app.PathOf(_repo), "count-objects")).Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task Page_shows_sizes_and_the_button_packs_a_repository_without_losing_anything()
    {
        // A force push, whose old commit must stay so that it can be undone.
        var lost = await _git.DoAsync(_work, "rev-parse", "HEAD");
        await _git.DoAsync(_work, "commit", "--amend", "--quiet", "-m", "başka");
        await _git.DoAsync(_work, "push", "--quiet", "--force", "origin", "main");
        Assert.NotEqual(0, await LooseAsync());

        var page = await _web.GetTextAsync("/admin/storage");
        Assert.Contains($"{_admin.Username}/proje", page);
        Assert.Contains("Henüz sıkıştırılmadı", page);
        Assert.Contains(" boş", page);
        Assert.Equal(HttpStatusCode.Redirect, (await _web.PostAsync("/admin/storage", "Maintain", ("repoId", $"{_repo.Id}"))).StatusCode);

        await Eventually.GetAsync(MaintainedAsync, at => at is not null);
        Assert.Equal(0, await LooseAsync());
        await app.AssertIntactAsync(_repo);
        await _git.DoAsync(_work, "--git-dir", app.PathOf(_repo), "cat-file", "-e", lost);
        Assert.Contains("Son sıkıştırma", await _web.GetTextAsync("/admin/storage"));
        Assert.Equal(3, (await _git.DoAsync(await _git.CloneAsync(_admin.Username, "proje"), "log", "--format=%H")).Split('\n').Length);
    }

    [Fact]
    public async Task Only_what_has_changed_and_was_not_done_lately_is_due()
    {
        var now = DateTimeOffset.UtcNow;
        async Task<bool> IsDoneAsync(DateTimeOffset created, DateTimeOffset? maintained)
        {
            await ChangeAsync(created, maintained);
            await Storage.MaintainDueAsync();
            await Eventually.GetAsync(() => Storage.ReadAsync(), report => report.Repos.All(r => !r.IsWaiting));
            return await MaintainedAsync() != maintained;
        }

        Assert.False(await IsDoneAsync(now, null));
        Assert.True(await IsDoneAsync(now.AddDays(-8), null));
        Assert.False(await IsDoneAsync(now.AddDays(-30), now.AddDays(-1)));
        Assert.True(await IsDoneAsync(now.AddDays(-30), now.AddDays(-8)));
        await app.WithServiceAsync((AppDbContext db) => db.Repositories.Where(r => r.Id == _repo.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.LastPushAt, now.AddDays(-20))));
        Assert.False(await IsDoneAsync(now.AddDays(-30), now.AddDays(-8)));
    }

    [Fact]
    public async Task Folder_of_nobody_is_named_and_kept()
    {
        var folder = Directory.CreateDirectory(Path.Combine(app.DataPath, "repos", "77777.git.orphan-1")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "x"), new string('x', 2048));

        var report = await Storage.ReadAsync();

        Assert.Contains(("77777.git.orphan-1", 2048L), report.Leftovers);
        Assert.Contains("77777.git.orphan-1", await _web.GetTextAsync("/admin/storage"));
        Assert.True(report.Repos.Single(r => r.Id == _repo.Id).Size > 0);
        Assert.True(report.DatabaseSize > 0);
        Assert.True(report.Disk!.Total > report.Disk.Free);
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task Others_do_not_get_in()
    {
        var user = await app.AddUserAsync("e" + Guid.NewGuid().ToString("N")[..8]);
        using var web = await WebClient.LoggedInAsync(app, user.Username);

        Assert.Equal(HttpStatusCode.Forbidden, (await web.GetAsync("/admin/storage")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await web.PostAsync("/admin/storage", "Maintain", ("repoId", $"{_repo.Id}"))).StatusCode);
        Assert.DoesNotContain("/admin/storage", await web.GetTextAsync("/"));
    }

    [Theory]
    [InlineData(1, 100, true)]
    [InlineData(4, 100, true)]
    [InlineData(6, 100, false)]
    [InlineData(1.9, 10, true)]
    [InlineData(2.1, 10, false)]
    public void Little_space_is_little_of_the_disk_or_less_than_a_large_push(double free, double total, bool isLow)
    {
        const long gigabyte = 1024L * 1024 * 1024;
        Assert.Equal(isLow, new DiskSpace((long)(free * gigabyte), (long)(total * gigabyte)).IsLow);
    }
}
