using System.IO.Compression;
using System.Net;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Repos;

namespace JustGitNet.Tests;

public sealed class TagTests(AppFixture app) : IClassFixture<AppFixture>
{
    private async Task<(Repository Repo, GitClient Git, string Work)> PrepareAsync(string owner)
    {
        var user = await app.AddUserAsync(owner);
        var repo = await app.AddRepoAsync(user, "proje");
        var git = new GitClient(app.BaseAddress, owner, app.TokenOf(owner));
        return (repo, git, await git.CloneAsync(owner, "proje"));
    }

    private async Task<(IReadOnlyList<TagInfo> Tags, bool IsCut)> ListAsync(Repository repo)
    {
        var path = await app.WithServiceAsync((RepoService repos) => Task.FromResult(repos.PathOf(repo.Id)));
        return await app.WithServiceAsync((GitReader reader) => reader.ListTagsAsync(path));
    }

    [Fact]
    public async Task Lists_tags_of_every_kind_with_the_commit_they_mark()
    {
        var (repo, git, work) = await PrepareAsync("etiketci");
        using var _ = git;
        await git.CommitAsync(work, "a.txt", "1\n", "Bir\n\nGövde");
        var first = await git.DoAsync(work, "rev-parse", "HEAD");
        await git.DoAsync(work, "tag", "sade");
        await git.DoAsync(work, "tag", "-a", "v1.0", "-m", "İlk sürüm\n\n- bir\n- iki <b>");
        await git.DoAsync(work, "tag", "-a", "ic-ice", "-m", "Tag'in tag'i", "v1.0");
        await git.DoAsync(work, "tag", "dosya", "HEAD:a.txt");
        await git.DoAsync(work, "tag", "klasör/ş");
        Assert.Empty((await ListAsync(repo)).Tags);
        await git.DoAsync(work, "push", "-q", "origin", "main", "--tags");

        var (tags, isCut) = await ListAsync(repo);
        Assert.False(isCut);
        Assert.Equal(["dosya", "ic-ice", "klasör/ş", "sade", "v1.0"], tags.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.Equal((first, "Bir", ""), Of("sade"));
        Assert.Equal((first, "İlk sürüm", "- bir\n- iki <b>"), Of("v1.0"));
        Assert.Equal(first, Of("klasör/ş").Item1);
        Assert.Null(Of("dosya").Item1);

        using var browser = await WebClient.LoggedInAsync(app, "etiketci");
        var page = await browser.GetTextAsync("/etiketci/proje/tags");
        Assert.Contains("İlk sürüm\n- bir\n- iki <b>", page);
        Assert.Contains($"/etiketci/proje/commit/{first}", page);
        Assert.Contains("/etiketci/proje/archive?tag=klas%C3%B6r%2F%C5%9F", page);
        Assert.DoesNotContain("iki <b>", await (await browser.GetAsync("/etiketci/proje/tags")).Content.ReadAsStringAsync());
        Assert.Contains(">v1.0</a>", await browser.GetTextAsync("/etiketci/proje"));

        (string?, string, string) Of(string name) => tags.Single(t => t.Name == name) is var t ? (t.Commit, t.Subject, t.Message) : default;
    }

    [Fact]
    public async Task The_newest_come_first_and_very_many_are_cut()
    {
        var (repo, git, work) = await PrepareAsync("cokedikli");
        using var _ = git;
        await git.CommitAsync(work, "a.txt", "1\n", "1");
        var id = await git.DoAsync(work, "rev-parse", "HEAD");
        await File.WriteAllTextAsync(Path.Combine(work, ".git", "packed-refs"),
            "# pack-refs with: peeled fully-peeled sorted \n" + string.Concat(Enumerable.Range(0, GitReader.MaxTags + 5).Select(i => $"{id} refs/tags/v1.{i:000}\n")));
        await git.DoAsync(work, "push", "-q", "origin", "main", "--tags");
        var (tags, isCut) = await ListAsync(repo);
        Assert.Equal((GitReader.MaxTags, true, $"v1.{GitReader.MaxTags + 4}"), (tags.Count, isCut, tags[0].Name));
    }

    [Fact]
    public async Task All_files_can_be_downloaded_as_one()
    {
        var (_, git, work) = await PrepareAsync("indiren");
        using var _ = git;
        Directory.CreateDirectory(Path.Combine(work, "src"));
        await git.CommitAsync(work, "src/ş.txt", "bir\n", "1");
        await git.DoAsync(work, "tag", "sürüm/1.0");
        var first = await git.DoAsync(work, "rev-parse", "HEAD");
        await git.CommitAsync(work, "b.txt", "iki\n", "2");
        await git.DoAsync(work, "push", "-q", "origin", "main", "--tags");
        await app.AddUserAsync("indiremeyen");

        using var browser = await WebClient.LoggedInAsync(app, "indiren");
        foreach (var (query, folder, files) in new[]
        {
            ("", "proje-main", new[] { "b.txt", "src/ş.txt" }), ("?branch=main", "proje-main", ["b.txt", "src/ş.txt"]),
            ("?tag=s%C3%BCr%C3%BCm%2F1.0", "proje-sürüm-1.0", ["src/ş.txt"]), ($"?commit={first}", $"proje-{first[..7]}", ["src/ş.txt"]),
        })
        {
            var response = await browser.GetAsync("/indiren/proje/archive" + query);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/zip", response.Content.Headers.ContentType!.MediaType);
            Assert.Equal((("attachment", folder + ".zip")), (response.Content.Headers.ContentDisposition!.DispositionType, response.Content.Headers.ContentDisposition.FileNameStar));
            using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync());
            Assert.Equal(files.Select(f => $"{folder}/{f}"), zip.Entries.Where(e => !e.FullName.EndsWith('/')).Select(e => e.FullName).Order(StringComparer.Ordinal));
            using var text = new StreamReader(zip.GetEntry($"{folder}/src/ş.txt")!.Open());
            Assert.Equal("bir\n", await text.ReadToEndAsync());
        }

        foreach (var query in new[] { "?tag=yok", "?tag=main", "?branch=--output%3Dx", "?branch=HEAD", "?commit=" + new string('0', 40), "?commit=" + first[..10] })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/indiren/proje/archive" + query)).StatusCode);
        }

        using var stranger = await WebClient.LoggedInAsync(app, "indiremeyen");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync("/indiren/proje/archive")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync("/indiren/proje/tags")).StatusCode);
    }

    [Fact]
    public async Task An_empty_repository_has_no_tags_and_nothing_to_download()
    {
        await app.AddRepoAsync(await app.AddUserAsync("etiketsiz"), "proje");
        using var browser = await WebClient.LoggedInAsync(app, "etiketsiz");
        Assert.Contains("Henüz tag yok", await browser.GetTextAsync("/etiketsiz/proje/tags"));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/etiketsiz/proje/archive")).StatusCode);
    }
}
