using JustGitNet.Data;
using JustGitNet.Pages;

namespace JustGitNet.Tests;

/// <summary>What the pages offer around a change.</summary>
public class DiffPageTests(AppFixture app) : IClassFixture<AppFixture>
{
    [Theory]
    [InlineData("Ayşe Öztürk", "AÖ")]
    [InlineData("ali", "A")]
    [InlineData("ilker inan", "İİ")]
    [InlineData("Ali Veli Can", "AC")]
    [InlineData("dependabot[bot]", "D")]
    [InlineData("a_b.c", "AC")]
    [InlineData("  ", "?")]
    [InlineData("🚂", "?")]
    public void Initials(string name, string expected)
    {
        Assert.Equal(expected, Avatar.InitialsOf(name));
        Assert.InRange(Avatar.ColourOf(name), 0, 5);
    }

    [Fact]
    public async Task Commit_shows_pictures_before_and_after_and_a_way_to_each_file()
    {
        var user = await app.AddUserAsync("resim");
        await app.AddRepoAsync(user, "proje");
        using var git = new GitClient(app.BaseAddress, "resim", app.TokenOf("resim"));
        using var web = await WebClient.LoggedInAsync(app, "resim");
        var work = await git.CloneAsync("resim", "proje");
        Directory.CreateDirectory(Path.Combine(work, "yeni klasör"));
        await File.WriteAllBytesAsync(Path.Combine(work, "yeni klasör", "ş#.png"), [0x89, (byte)'P', (byte)'N', (byte)'G', 0, 1]);
        await git.DoAsync(work, "add", ".");
        await git.CommitAsync(work, "a.txt", "1", "ilk");
        var first = await git.DoAsync(work, "rev-parse", "HEAD");
        await File.WriteAllBytesAsync(Path.Combine(work, "yeni klasör", "ş#.png"), [0x89, (byte)'P', (byte)'N', (byte)'G', 0, 2]);
        File.Delete(Path.Combine(work, "a.txt"));
        await git.DoAsync(work, "add", "-A");
        await git.CommitAsync(work, "b.txt", "2", "ikinci");
        var second = await git.DoAsync(work, "rev-parse", "HEAD");
        await git.DoAsync(work, "push", "--quiet", "origin", "main");
        const string picture = "yeni%20klas%C3%B6r/%C5%9F%23.png";

        var html = await web.GetTextAsync($"/resim/proje/commit/{second}");
        var beginning = await web.GetTextAsync($"/resim/proje/commit/{first}");

        Assert.Contains($"<img src=\"/resim/proje/raw/{picture}?commit={first}\"", html);
        Assert.Contains($"<img src=\"/resim/proje/raw/{picture}?commit={second}\"", html);
        Assert.Contains($"/files/a.txt?commit={first}\" title=\"Silinmeden önceki", html);
        Assert.Contains($"/files/b.txt?commit={second}\" title=\"Bu commit'teki hali\">Dosyayı aç", html);
        Assert.Contains("href=\"#f3\"", html);
        Assert.Contains("id=\"f3\"", html);
        Assert.DoesNotContain("Önce<", beginning);
        Assert.Contains("Yeni<", beginning);
        Assert.Equal(6, (await (await web.GetAsync($"/resim/proje/raw/{picture}?commit={first}")).Content.ReadAsByteArrayAsync()).Length);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await web.GetAsync($"/resim/proje/files/a.txt?commit={first}")).StatusCode);
    }
}
