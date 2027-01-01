using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Learning;
using JustGitNet.Outside;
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

/// <summary>Each of these requests runs a git of its own, and may take hours.</summary>
public sealed class GitLimiter() : CallLimiter(AtOnce, Waiting, together: AtOnceTogether)
{
    public const int AtOnce = 8;
    public const int Waiting = 40;

    /// <summary>Of all users, so that a few accounts cannot fill the server with processes.</summary>
    public const int AtOnceTogether = 32;
}

public sealed partial class GitHttpHandler(
    AccessTokenService tokens,
    AccessService access,
    RepoService repos,
    GitRunner git,
    GitReader reader,
    SecretScanner scanner,
    Journey journey,
    PushLog pushes,
    PushEvents events,
    PullService pulls,
    ImportService imports,
    GitLimiter limiter,
    TokenFailureLog failures,
    AppDbContext db,
    IOptions<AppOptions> options,
    TimeProvider time,
    ILogger<GitHttpHandler> logger)
{
    public const string UploadPack = "git-upload-pack";
    public const string ReceivePack = "git-receive-pack";

    private const string ArchivedMessage = "Bu repo arşivlendi, yalnızca okunabilir. Sahibi ayarlardan arşivden çıkarabilir.";

    // A clone or fetch request only lists commit ids.
    private const long MaxUploadPackRequest = 64 * 1024 * 1024;

    // Every refused branch becomes an argument of the git command, whose length is limited.
    private const int MaxDenied = 100;
    private const int MaxDeniedNameLength = 16 * 1024;

    // For the largest push over a slow line. Without an end, a byte now and then would hold a git process for ever.
    private static readonly TimeSpan MaxBodyTime = TimeSpan.FromHours(6);

    // What the server keeps for itself is neither listed nor changed by a client.
    private static readonly string[] Hidden = ["-c", $"transfer.hideRefs={PushLog.HiddenPrefix}", "-c", "receive.advertisePushOptions=true"];

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public async Task AdvertiseAsync(HttpContext context, string owner, string repo, string? service)
    {
        if (service is not (UploadPack or ReceivePack))
        {
            await RefuseAsync(context, StatusCodes.Status400BadRequest, "Bu git isteği desteklenmiyor.");
            return;
        }

        if (await AuthorizeAsync(context, owner, repo, service) is not var (user, found, _))
        {
            return;
        }

        context.Response.ContentType = $"application/x-{service}-advertisement";
        await GuardAsync(context, user, () => ExchangeAsync(
            context,
            [.. Hidden, service["git-".Length..], "--stateless-rpc", "--http-backend-info-refs", repos.PathOf(found.Repo.Id)],
            Stream.Null,
            prefix: Packet($"# service={service}\n") + "0000"));
    }

    public async Task UploadPackAsync(HttpContext context, string owner, string repo)
    {
        if (await AuthorizeAsync(context, owner, repo, UploadPack) is not var (user, found, _))
        {
            return;
        }

        context.Response.ContentType = $"application/x-{UploadPack}-result";
        await GuardAsync(context, user, async () =>
        {
            var exitCode = await ExchangeAsync(
                context, [.. Hidden, "upload-pack", "--stateless-rpc", repos.PathOf(found.Repo.Id)], OpenBody(context, MaxUploadPackRequest));
            if (exitCode == 0)
            {
                await journey.ReachAsync(user, Station.Clone);
            }
        });
    }

    public async Task ReceivePackAsync(HttpContext context, string owner, string repo)
    {
        if (await AuthorizeAsync(context, owner, repo, ReceivePack) is var (user, found, agent))
        {
            await GuardAsync(context, user, () => ReceivePackAsync(context, user, found, agent));
        }
    }

    private async Task ReceivePackAsync(HttpContext context, User user, RepoAccess found, string? agent)
    {
        var path = repos.PathOf(found.Repo.Id);
        var body = OpenBody(context, options.Value.MaxPushBytes, mayPause: true);
        var push = await PushCommands.ReadAsync(body, context.RequestAborted);

        // The client decides how long the list takes to arrive, so the answer from before it may be outdated.
        if (await RefreshAsync(user, found, context.RequestAborted) is not var (currentUser, current) || current.Level < RepoLevel.Write)
        {
            await RefuseAsync(context, StatusCodes.Status403Forbidden, "Bu repoya push yetkiniz yok.");
            return;
        }

        if (current.Repo.IsArchived)
        {
            await RefuseAsync(context, StatusCodes.Status403Forbidden, ArchivedMessage);
            return;
        }

        var rights = await access.BranchRightsAsync(currentUser, current, context.RequestAborted);
        var taken = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? (await git.RunAsync(["--git-dir", path, "for-each-ref", "--format=%(refname)", "refs/heads", "refs/tags"], context.RequestAborted)).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            : null;
        var decision = PushPolicy.Decide(push.Commands, rights, push.Atomic, isAgent: agent is not null, taken);
        if (decision.Denied.Count > MaxDenied || decision.Denied.Sum(d => d.RefName.Length) > MaxDeniedNameLength)
        {
            await RefuseAsync(context, StatusCodes.Status403Forbidden, "Bu push'ta yetkiniz olmayan branch'ler var.");
            return;
        }

        // Maintenance stays in the foreground: detached, it would outlive this request and hold the
        // repository's files open.
        List<string> args = [.. Hidden, "-c", "gc.autoDetach=false", "-c", "maintenance.autoDetach=false"];
        foreach (var rule in decision.HideRules(push.Commands, MaxDenied, MaxDeniedNameLength))
        {
            args.AddRange(["-c", $"receive.hideRefs={rule}"]);
        }

        if (decision.DenyNonFastForwards)
        {
            args.AddRange(["-c", "receive.denyNonFastForwards=true"]);
        }

        // Channel 2 of the side band is what git prints as "remote: ...".
        var messages = push.SideBand
            ? string.Concat(decision.Denied.Select(d => Packet($"\u0002JustGitNet: {d.Message}\n")))
            : "";
        if (push.SideBand && await InviteAsync(context, current, path, push.Commands, refusedAny: decision.Denied.Count > 0) is { } invitation)
        {
            messages += invitation;
        }

        context.Response.ContentType = $"application/x-{ReceivePack}-result";
        var refused = decision.Denied.Select(d => d.RefName).ToHashSet(StringComparer.Ordinal);
        List<RefCommand> allowed = [.. push.Commands.Where(c => !refused.Contains(c.RefName))];
        List<string> news = [.. allowed.Where(c => !c.IsDelete).Select(c => c.NewId)];

        // That something is no secret after all is for a person to say.
        var isUnchecked = news.Count > 0 && agent is null && push.Options.Contains(SecretGate.Bypass);
        var pending = await pushes.PrepareAsync(path, allowed, isUnchecked, context.RequestAborted);
        await using var gate = news.Count > 0 && !isUnchecked ? SecretGate.Open(scanner, options.Value.HooksPath, path, news, logger) : null;
        var report = new PushReport(push.SideBand);
        IReadOnlyList<RefCommand> landed = [];
        try
        {
            await ExchangeAsync(
                context, [.. args, .. gate?.Arguments ?? [], "receive-pack", "--stateless-rpc", path], body, report, push.Raw, messages, gate?.Environment);
        }
        finally
        {
            // Before a large push, git sends an empty one to find out whether the server lets it in.
            if (pending.Commands.Count > 0)
            {
                landed = await pushes.SettleAsync(user, found.Repo.Id, path, pending, report.ReadLanded(), agent);
            }
        }

        if (landed.Count > 0)
        {
            if (gate is { WasAsked: false } && landed.Any(c => !c.IsDelete))
            {
                logger.LogError("A push was not checked for secrets, because git did not run the hook in {Folder}. Programs must be allowed to run there", options.Value.HooksPath);
            }

            // The push has landed, so this is not given up when the client disconnects.
            await reader.FixHeadAsync(path, CancellationToken.None);
            var now = time.GetUtcNow();
            await db.Repositories.Where(r => r.Id == found.Repo.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.LastPushAt, now), CancellationToken.None);
            logger.LogInformation("{User} pushed to {Owner}/{Repo}", user.Username, found.Repo.Owner.Username, found.Repo.Name);
            events.Announce(user, found.Repo.Id, landed);
            await pulls.SettleAsync(user, found.Repo.Id, path, landed);
            await journey.ReachByPushAsync(user, path, landed);
        }
    }

    /// <summary>For the first push of a branch: where to ask for its merge.</summary>
    private async Task<string?> InviteAsync(HttpContext context, RepoAccess found, string path, IReadOnlyList<RefCommand> commands, bool refusedAny)
    {
        const string prefix = "refs/heads/";
        if (refusedAny || commands is not [{ IsCreate: true, IsDelete: false } command] || !command.RefName.StartsWith(prefix, StringComparison.Ordinal)
            || !(await reader.ListBranchesAsync(path, context.RequestAborted)).Any(b => b.IsDefault))
        {
            return null;
        }

        var name = command.RefName[prefix.Length..];
        var address = $"{options.Value.AddressFor(context.Request)}/{found.Repo.Owner.Username}/{found.Repo.Name}/pulls/new?branch={Uri.EscapeDataString(name)}";
        return Packet($"\u0002PR açmak için: {address}\n");
    }

    private async Task<(User User, RepoAccess Access)?> RefreshAsync(User user, RepoAccess found, CancellationToken ct) =>
        await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == user.Id && u.IsActive, ct) is { } current
        && await access.FindAsync(current, found.Repo.Id, ct) is { } level
            ? (current, level)
            : null;

    private static string Packet(string text) => $"{Encoding.UTF8.GetByteCount(text) + 4:x4}{text}";

    /// <summary>Checks the credentials and the access. When it returns null, the response is complete. The agent is the name of a token for agents.</summary>
    private async Task<(User User, RepoAccess Access, string? Agent)?> AuthorizeAsync(HttpContext context, string owner, string repo, string service)
    {
        context.Response.Headers.CacheControl = "no-cache";
        var credentials = ReadCredentials(context.Request);
        var login = credentials is var (name, token) ? await tokens.LoginAsync(name, token, context.RequestAborted) : null;
        if (login is null)
        {
            if (credentials is not null)
            {
                // Not the name: some clients put the token there.
                failures.Add("Git", ClientIp.Of(context));
            }

            context.Response.Headers.WWWAuthenticate = "Basic realm=\"JustGitNet\"";
            await RefuseAsync(context, StatusCodes.Status401Unauthorized, "Git, şifre yerine erişim token'ı ister. Token'ı sitedeki Hesabım sayfasından oluşturun.");
            return null;
        }

        if (await access.FindAsync(login.User, owner, repo, context.RequestAborted) is not { } found || !login.Covers(found.Repo))
        {
            await RefuseAsync(context, StatusCodes.Status404NotFound, "Repo bulunamadı ya da bu token ile erişim izniniz yok.");
            return null;
        }

        if (service == ReceivePack && login.Rights < TokenRights.Agent)
        {
            await RefuseAsync(context, StatusCodes.Status403Forbidden, "Bu token yalnızca okuyabilir. Push için okuma ve yazma izni olan bir token oluşturun.");
            return null;
        }

        if (service == ReceivePack && found.Level < RepoLevel.Write)
        {
            await RefuseAsync(context, StatusCodes.Status403Forbidden, "Bu repoya push yetkiniz yok.");
            return null;
        }

        if (service == ReceivePack && found.Repo.IsArchived)
        {
            await RefuseAsync(context, StatusCodes.Status403Forbidden, ArchivedMessage);
            return null;
        }

        if (service == ReceivePack && await imports.IsRunningAsync(found.Repo.Id, context.RequestAborted))
        {
            await RefuseAsync(context, StatusCodes.Status409Conflict, "Bu repo şu anda başka bir yerden içe aktarılıyor. Bitince push yapabilirsiniz.");
            return null;
        }

        return (login.User, found, login.Rights == TokenRights.Agent ? login.Name : null);
    }

    private static (string Name, string Token)? ReadCredentials(HttpRequest request)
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
    private LimitedStream OpenBody(HttpContext context, long maxBytes, bool mayPause = false)
    {
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = null;
        }

        // git can pause for minutes while it prepares the rest of a large push. IdleTimeout still applies.
        if (mayPause && context.Features.Get<IHttpMinRequestBodyDataRateFeature>() is { } rate)
        {
            rate.MinDataRate = null;
        }

        var body = context.Request.Body;
        if ("gzip".Equals(context.Request.Headers.ContentEncoding, StringComparison.OrdinalIgnoreCase))
        {
            body = new GZipStream(body, CompressionMode.Decompress, leaveOpen: true);
            context.Response.RegisterForDispose(body);
        }

        return new LimitedStream(
            body,
            maxBytes,
            options.Value.IdleTimeout,
            MaxBodyTime);
    }

    private async Task<int> ExchangeAsync(
        HttpContext context, IReadOnlyList<string> args, Stream input, PushReport? report = null, byte[]? head = null, string prefix = "",
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var protocol = context.Request.Headers["Git-Protocol"].ToString();
        using var process = git.Start(args, ProtocolPattern().IsMatch(protocol) ? protocol : null, environment);
        var exchange = new GitExchange(process, context) { IsPush = report is not null, Report = report, Head = head, Prefix = Encoding.UTF8.GetBytes(prefix) };
        var exitCode = await exchange.RunAsync(input);
        if (exitCode != 0 && !context.Response.HasStarted)
        {
            await RefuseAsync(context, StatusCodes.Status500InternalServerError, "Sunucuda git çalıştırılamadı.");
        }

        return exitCode;
    }

    /// <summary>Turns what a client can do wrong into an answer.</summary>
    private async Task GuardAsync(HttpContext context, User user, Func<Task> serve)
    {
        try
        {
            using var lease = await limiter.EnterAsync(user.Id, context.RequestAborted);
            if (!lease.IsAcquired)
            {
                context.Response.Headers.RetryAfter = "10";
                await RefuseAsync(context, StatusCodes.Status429TooManyRequests, "Aynı anda çok fazla git isteğiniz var. Biraz sonra yeniden deneyin.");
                return;
            }

            await serve();
        }
        catch (PayloadTooLargeException)
        {
            await EndAsync(context, StatusCodes.Status413PayloadTooLarge, "Gönderilen veri izin verilen boyuttan büyük.");
        }
        catch (ClientSilentException)
        {
            await EndAsync(context, StatusCodes.Status408RequestTimeout, "Bağlantı uzun süre sessiz kaldı ya da çok yavaştı.");
        }
        catch (InvalidDataException)
        {
            await EndAsync(context, StatusCodes.Status400BadRequest, "İstek gövdesi bozuk.");
        }
        catch (Exception error) when (context.RequestAborted.IsCancellationRequested && error is (OperationCanceledException or IOException))
        {
            logger.LogInformation("The client disconnected during {Path}", context.Request.Path);
        }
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
