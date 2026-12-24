using JustGitNet.Access;
using JustGitNet.Git;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace JustGitNet.Pages.Repo;

/// <summary>Sends a file exactly as it is, for downloading it and for the pictures on the pages.</summary>
public sealed class RawModel(AccessService access, RepoService repos, GitReader reader, IOptions<AppOptions> options, FileReader files)
    : PathPageModel(access, repos, reader, options, files)
{
    public async Task<IActionResult> OnGetAsync(string owner, string repo, string? path, string? branch, string? commit, CancellationToken ct)
    {
        if (!await FindAsync(owner, repo, path, branch, commit, ct) || Entry is not { Kind: EntryKind.File } file)
        {
            return NotFound();
        }

        // Anyone who may push decides what is in it. A browser must save it and never open it as a page of this site.
        var disposition = new ContentDispositionHeaderValue("attachment");
        disposition.SetHttpFileName(file.Name);
        Response.Headers.ContentDisposition = disposition.ToString();
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
        Response.ContentType = Picture.TypeOf(file.Name) ?? "application/octet-stream";
        Response.ContentLength = file.Size;
        if (HttpMethods.IsHead(Request.Method))
        {
            return new EmptyResult();
        }

        using var process = Files.Open(DiskPath, file);
        try
        {
            await process.StandardOutput.BaseStream.CopyToAsync(Response.Body, ct);
        }
        finally
        {
            GitRunner.Kill(process);
        }

        return new EmptyResult();
    }
}
