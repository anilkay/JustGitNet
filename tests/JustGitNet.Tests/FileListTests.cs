using System.Net;
using System.Net.Http.Json;
using JustGitNet.Data;

namespace JustGitNet.Tests;

public class FileListTests(AppFixture app) : IClassFixture<AppFixture>
{
    private sealed record Listed(string[] Paths, bool IsCut);

    [Fact]
    public async Task All_paths_of_a_branch_are_listed_for_those_who_may_read()
    {
        var user = await app.AddUserAsync("bulan");
        await app.AddUserAsync("yabanci");
        await app.AddRepoAsync(user, "proje");
        await app.AddRepoAsync(user, "bos");
        using var git = new GitClient(app.BaseAddress, "bulan", app.TokenOf("bulan"));
        var work = await git.CloneAsync("bulan", "proje");
        Directory.CreateDirectory(Path.Combine(work, "a", "ş b"));
        await File.WriteAllTextAsync(Path.Combine(work, "a", "ş b", "c.txt"), "x");
        await git.DoAsync(work, "add", ".");
        await git.CommitAsync(work, "z.txt", "1", "ilk");
        await git.DoAsync(work, "push", "--quiet", "origin", "main");
        await git.DoAsync(work, "rm", "--quiet", "z.txt");
        await git.CommitAsync(work, "y.txt", "1", "ikinci");
        await git.DoAsync(work, "push", "--quiet", "origin", "HEAD:refs/heads/dal/bir");
        using var web = await WebClient.LoggedInAsync(app, "bulan");
        using var stranger = await WebClient.LoggedInAsync(app, "yabanci");

        async Task<string[]> ListAsync(string address) => (await (await web.GetAsync(address)).Content.ReadFromJsonAsync<Listed>())!.Paths;

        Assert.Equal(["a/ş b/c.txt", "z.txt"], await ListAsync("/bulan/proje/file-list"));
        Assert.Equal(["a/ş b/c.txt", "y.txt"], await ListAsync("/bulan/proje/file-list?branch=dal/bir"));
        Assert.Empty(await ListAsync("/bulan/bos/file-list"));
        Assert.Equal(HttpStatusCode.NotFound, (await web.GetAsync("/bulan/proje/file-list?branch=yok")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync("/bulan/proje/file-list")).StatusCode);
    }
}
