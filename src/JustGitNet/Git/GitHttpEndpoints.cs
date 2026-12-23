using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace JustGitNet.Git;

public static class GitHttpEndpoints
{
    /// <summary>Git's "smart HTTP" protocol. These addresses use Basic credentials, never the web session.</summary>
    public static void MapGitHttp(this WebApplication app)
    {
        var repo = app.MapGroup("/{owner}/{repo}.git");
        repo.MapGet("/info/refs", (HttpContext context, GitHttpHandler git, string owner, string repo, string? service) =>
            git.AdvertiseAsync(context, owner, repo, service));
        repo.MapPost("/" + GitHttpHandler.UploadPack, (HttpContext context, GitHttpHandler git, string owner, string repo) =>
            git.UploadPackAsync(context, owner, repo));
        repo.MapPost("/" + GitHttpHandler.ReceivePack, (HttpContext context, GitHttpHandler git, string owner, string repo) =>
            git.ReceivePackAsync(context, owner, repo));
    }
}

public sealed partial class GitHttpHandler(
    AccountService accounts,
    AccessService access,
    RepoService repos,
    GitRunner git,
    GitReader reader,
    AppDbContext db,
    IOptions<AppOptions> options,
    TimeProvider time,
    ILogger<GitHttpHandler> logger)
{
    public const string UploadPack = "git-upload-pack";
    public const string ReceivePack = "git-receive-pack";

    // A clone or fetch request only lists commit ids.
    private const long MaxUploadPackRequest = 64 * 1024 * 1024;

    // Sent by git before a large push, to find out whether the server lets it in.
    private const int ProbeLength = 4;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public async Task AdvertiseAsync(HttpContext context, string owner, string repo, string? service)
    {
        if (service is not (UploadPack or ReceivePack))
        {
            await RefuseAsync(context, StatusCodes.Status400BadRequest, "Bu git isteği desteklenmiyor.");
            return;
        }

        if (await AuthorizeAsync(context, owner, repo, service) is not var (_, found))
        {
            return;
        }

        context.Response.ContentType = $"application/x-{service}-advertisement";
        await ExchangeAsync(
            context,
            [service["git-".Length..], "--stateless-rpc", "--http-backend-info-refs", repos.PathOf(found.Repo.Id)],
            Stream.Null,
            prefix: Encoding.ASCII.GetBytes($"{service.Length + 15:x4}# service={service}\n0000"));
    }

    public async Task UploadPackAsync(HttpContext context, string owner, string repo)
    {
        if (await AuthorizeAsync(context, owner, repo, UploadPack) is not var (_, found))
        {
            return;
        }

        context.Response.ContentType = $"application/x-{UploadPack}-result";
        await ExchangeAsync(
            context, ["upload-pack", "--stateless-rpc", repos.PathOf(found.Repo.Id)], OpenBody(context, MaxUploadPackRequest));
    }

    public async Task ReceivePackAsync(HttpContext context, string owner, string repo)
    {
        if (await AuthorizeAsync(context, owner, repo, ReceivePack) is not var (user, found))
        {
            return;
        }

        var path = repos.PathOf(found.Repo.Id);
        var body = OpenBody(context, options.Value.MaxPushBytes);
        context.Response.ContentType = $"application/x-{ReceivePack}-result";

        // Maintenance stays in the foreground: detached, it would outlive this request and hold the
        // repository's files open.
        var exitCode = await ExchangeAsync(
            context,
            ["-c", "gc.autoDetach=false", "-c", "maintenance.autoDetach=false", "receive-pack", "--stateless-rpc", path],
            body,
            isPush: true);

        if (exitCode == 0 && body.BytesRead > ProbeLength)
        {
            // The push has landed, so this is not given up when the client disconnects.
            await reader.FixHeadAsync(path, CancellationToken.None);
            var now = time.GetUtcNow();
            await db.Repositories.Where(r => r.Id == found.Repo.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.LastPushAt, now), CancellationToken.None);
            logger.LogInformation("{User} pushed to {Owner}/{Repo}", user.Username, found.Repo.Owner.Username, found.Repo.Name);
        }
    }

    /// <summary>Checks the credentials and the access. When it returns null, the response is complete.</summary>
    private async Task<(User User, RepoAccess Access)?> AuthorizeAsync(HttpContext context, string owner, string repo, string service)
    {
        context.Response.Headers.CacheControl = "no-cache";
        var login = ReadCredentials(context.Request) is var (name, password)
            ? await accounts.LoginAsync(name, password, ClientIp.Of(context), context.RequestAborted)
            : new LoginResult(LoginStatus.Failed, null);
        if (login.Status == LoginStatus.Throttled)
        {
            await RefuseAsync(context, StatusCodes.Status429TooManyRequests, "Çok fazla hatalı deneme. 15 dakika sonra yeniden deneyin.");
            return null;
        }

        if (login.User is not { } user)
        {
            context.Response.Headers.WWWAuthenticate = "Basic realm=\"JustGitNet\"";
            await RefuseAsync(context, StatusCodes.Status401Unauthorized, "Kullanıcı adı ve şifre gerekli.");
            return null;
        }

        if (await access.FindAsync(user, owner, repo, context.RequestAborted) is not { } found)
        {
            await RefuseAsync(context, StatusCodes.Status404NotFound, "Repo bulunamadı veya erişim izniniz yok.");
            return null;
        }

        if (service == ReceivePack && found.Level < RepoLevel.Write)
        {
            await RefuseAsync(context, StatusCodes.Status403Forbidden, "Bu repoya push yetkiniz yok.");
            return null;
        }

        return (user, found);
    }

    private static (string Name, string Password)? ReadCredentials(HttpRequest request)
    {
        if (!AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var header)
            || !"Basic".Equals(header.Scheme, StringComparison.OrdinalIgnoreCase)
            || header.Parameter is null)
        {
            return null;
        }

        try
        {
            var credentials = StrictUtf8.GetString(Convert.FromBase64String(header.Parameter));
            return credentials.IndexOf(':') is >= 0 and var colon ? (credentials[..colon], credentials[(colon + 1)..]) : null;
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>The request body as git wrote it, limited after decompression so that a small body cannot grow without end.</summary>
    private static LimitedStream OpenBody(HttpContext context, long maxBytes)
    {
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = null;
        }

        // git can pause for a long time while it prepares the rest of a large push.
        if (context.Features.Get<IHttpMinRequestBodyDataRateFeature>() is { } rate)
        {
            rate.MinDataRate = null;
        }

        var body = context.Request.Body;
        return new LimitedStream(
            "gzip".Equals(context.Request.Headers.ContentEncoding, StringComparison.OrdinalIgnoreCase)
                ? new GZipStream(body, CompressionMode.Decompress)
                : body,
            maxBytes);
    }

    /// <summary>Runs git for this request. Returns its exit code, or null when the exchange failed.</summary>
    private async Task<int?> ExchangeAsync(
        HttpContext context, IReadOnlyList<string> args, Stream input, bool isPush = false, ReadOnlyMemory<byte> prefix = default)
    {
        var protocol = context.Request.Headers["Git-Protocol"].ToString();
        using var process = git.Start(args, ProtocolPattern().IsMatch(protocol) ? protocol : null);
        try
        {
            var exitCode = await new GitExchange(process, context) { IsPush = isPush, Prefix = prefix }.RunAsync(input);
            if (exitCode != 0 && !context.Response.HasStarted)
            {
                await RefuseAsync(context, StatusCodes.Status500InternalServerError, "Sunucuda git çalıştırılamadı.");
            }

            return exitCode;
        }
        catch (PayloadTooLargeException)
        {
            await EndAsync(context, StatusCodes.Status413PayloadTooLarge, "Gönderilen veri izin verilen boyuttan büyük.");
        }
        catch (InvalidDataException)
        {
            await EndAsync(context, StatusCodes.Status400BadRequest, "İstek gövdesi bozuk.");
        }
        catch (Exception error) when (context.RequestAborted.IsCancellationRequested && error is (OperationCanceledException or IOException))
        {
            logger.LogInformation("The client disconnected during {Path}", context.Request.Path);
        }

        return null;
    }

    private static Task EndAsync(HttpContext context, int status, string message)
    {
        if (!context.Response.HasStarted)
        {
            return RefuseAsync(context, status, message);
        }

        // Too late for a status code; a broken connection at least tells git that this went wrong.
        context.Abort();
        return Task.CompletedTask;
    }

    /// <summary>git shows a plain text explanation to its user as "remote: ...".</summary>
    private static Task RefuseAsync(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "text/plain; charset=utf-8";
        return context.Response.WriteAsync(message + "\n", context.RequestAborted);
    }

    [GeneratedRegex(@"^version=[0-2]\z")]
    private static partial Regex ProtocolPattern();
}
