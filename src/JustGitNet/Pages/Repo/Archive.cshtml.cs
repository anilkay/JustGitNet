using JustGitNet.Access;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace JustGitNet.Pages.Repo;

/// <summary>Sends all files of a branch, a tag or a commit as one zip file.</summary>
public sealed class ArchiveModel(
    AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, FileReader files, ILogger<ArchiveModel> logger)
    : RepoPageModel(access, repos, reader, options)
{
    public async Task<IActionResult> OnGetAsync(string owner, string repo, string? branch, string? tag, string? commit, CancellationToken ct)
    {
        if (!await LoadAsync(owner, repo, ct) || await FindAsync(branch, tag, commit, ct) is not var (id, label))
        {
            return NotFound();
        }

        // A name may have slashes and signs that no file name can have everywhere.
        var name = $"{Access.Repo.Name}-{new string([.. label.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-')])}";
        var disposition = new ContentDispositionHeaderValue("attachment");
        disposition.SetHttpFileName(name + ".zip");
        Response.Headers.ContentDisposition = disposition.ToString();
        Response.ContentType = "application/zip";
        if (HttpMethods.IsHead(Request.Method))
        {
            return new EmptyResult();
        }

        using var process = files.OpenArchive(DiskPath, id, name);
        try
        {
            await process.StandardOutput.BaseStream.CopyToAsync(Response.Body, ct);
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0)
            {
                // The download has begun, so breaking it off is the only way left to say that it is not complete.
                logger.LogError("git archive failed in repository {Id}.", Access.Repo.Id);
                HttpContext.Abort();
            }
        }
        finally
        {
            GitRunner.Kill(process);
        }

        return new EmptyResult();
    }

    /// <summary>Only names from the lists and a commit that is found are accepted, so text from the address never reaches git.</summary>
    private async Task<(string Id, string Label)?> FindAsync(string? branch, string? tag, string? commit, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(tag))
        {
            return (await Reader.ListTagsAsync(DiskPath, ct)).Tags.FirstOrDefault(t => t.Name == tag) is { Commit: { } marked } ? (marked, tag) : null;
        }

        if (!string.IsNullOrEmpty(commit))
        {
            return await Reader.FindCommitAsync(DiskPath, commit, ct) is { } found ? (found.Info.Id, found.Info.Id[..7]) : null;
        }

        return (string.IsNullOrEmpty(branch) ? Branches.FirstOrDefault() : Branches.FirstOrDefault(b => b.Name == branch)) is { } tip ? (tip.Tip, tip.Name) : null;
    }
}
