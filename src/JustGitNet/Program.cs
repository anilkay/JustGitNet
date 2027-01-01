using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using JustGitNet;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Api;
using JustGitNet.Backup;
using JustGitNet.Data;
using JustGitNet.Git;
using JustGitNet.Learning;
using JustGitNet.Mcp;
using JustGitNet.Outside;
using JustGitNet.Repos;
using JustGitNet.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.WebEncoders;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;
var isAdminCommand = args is ["admin", ..];
if (isAdminCommand)
{
    builder.Logging.SetMinimumLevel(LogLevel.Warning).AddFilter(null, LogLevel.Warning);
}

services.AddOptions<AppOptions>()
    .BindConfiguration(AppOptions.Section)
    .PostConfigure<IWebHostEnvironment>((options, environment) =>
        options.DataPath = Path.GetFullPath(options.DataPath, environment.ContentRootPath));

services.AddDbContext<AppDbContext>((provider, db) =>
    db.UseSqlite($"Data Source={provider.GetRequiredService<IOptions<AppOptions>>().Value.DatabasePath}"));

services.AddDataProtection().SetApplicationName("JustGitNet");
services.AddOptions<KeyManagementOptions>().Configure<IOptions<AppOptions>, ILoggerFactory>((keys, options, loggers) =>
    keys.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(options.Value.KeysPath), loggers));

services.AddSingleton<TrustedNetworks>();
services.AddOptions<ForwardedHeadersOptions>().Configure<TrustedNetworks>((forwarded, trusted) =>
{
    forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    forwarded.KnownProxies.Clear();
    forwarded.KnownIPNetworks.Clear();
    foreach (var network in trusted.All)
    {
        forwarded.KnownIPNetworks.Add(network);
    }
});

services.AddSingleton(TimeProvider.System);
services.AddSingleton<GitRunner>();
services.AddSingleton<GitReader>();
services.AddSingleton<FileReader>();
services.AddSingleton<CodeSearch>();
services.AddSingleton<SecretScanner>();
services.AddSingleton<BackupService>();
services.AddSingleton<LoginThrottle>();
services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
services.AddScoped<AccountService>();
services.AddScoped<AuditLog>();
services.AddScoped<AccessTokenService>();
services.AddScoped<AccessService>();
services.AddScoped<PermissionService>();
services.AddScoped<RepoService>();
services.AddScoped<PushLog>();
services.AddSingleton<Merger>();
services.AddSingleton<TreeEditor>();
services.AddSingleton<LineFixer>();
services.AddSingleton<ConflictSolver>();
services.AddScoped<PullService>();
services.AddScoped<WaitingService>();
services.AddScoped<EditService>();
services.AddScoped<CheckService>();
services.AddScoped<Journey>();
services.AddScoped<GitHttpHandler>();
services.AddSingleton<GitLimiter>();
services.AddSingleton<McpLimiter>();
services.AddSingleton<StatusLimiter>();
services.AddSingleton<TokenFailureLog>();
services.AddScoped<McpTools>();
services.AddScoped<McpHandler>();

// Everything that calls other servers.
services.AddHttpContextAccessor();
services.AddSingleton<OutsideGuard>();
services.AddSingleton<SecretBox>();
services.AddSingleton<JobQueue>();
services.AddHostedService(provider => provider.GetRequiredService<JobQueue>());
services.AddHostedService<OutsideStart>();
services.AddSingleton<RemoteGit>();
services.AddScoped<RemoteFetch>();
services.AddScoped<ImportService>();
services.AddSingleton<MirrorTiming>();
services.AddScoped<MirrorService>();
services.AddHostedService<MirrorTimer>();
services.AddSingleton<PushEvents>();
services.AddSingleton<StorageService>();
services.AddHostedService<StorageTimer>();
services.AddSingleton<WebhookTiming>();
services.AddScoped<WebhookPayloads>();
services.AddScoped<WebhookSender>();
services.AddScoped<WebhookService>();
services.AddHttpClient(WebhookSender.ClientName, client => client.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(provider => provider.GetRequiredService<OutsideGuard>().CreateHandler())
    .RemoveAllLoggers();

services.AddSessions();
services.AddAntiforgery(antiforgery =>
{
    antiforgery.Cookie.Name = "justgitnet-form";
    antiforgery.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
});
services.AddRazorPages(pages =>
{
    pages.Conventions.AuthorizeFolder("/");
    pages.Conventions.AuthorizeFolder("/Admin", Session.AdminPolicy);
    pages.Conventions.AllowAnonymousToPage("/Login");
    pages.Conventions.AllowAnonymousToPage("/Error");
});

// Turkish letters go out as they are; characters that matter to HTML are still encoded.
services.Configure<WebEncoderOptions>(encoder => encoder.TextEncoderSettings = new TextEncoderSettings(UnicodeRanges.All));

var app = builder.Build();
if (BackupCommands.Handles(args))
{
    // Before the data folder is prepared: a restore needs it empty, and a backup must not make a new one in the wrong place.
    Console.OutputEncoding = Encoding.UTF8;
    return await BackupCommands.RunAsync(
        args, app.Services, Console.OpenStandardInput, () => Console.IsOutputRedirected ? Console.OpenStandardOutput() : null, Console.Error);
}

await Startup.InitializeAsync(app.Services);

if (isAdminCommand)
{
    Console.OutputEncoding = Encoding.UTF8;
    if (Console.IsInputRedirected)
    {
        // Windows would read a piped password in its old code page and quietly store a different one.
        Console.SetIn(new StreamReader(Console.OpenStandardInput(), Encoding.UTF8));
    }

    return await AdminCommands.RunAsync(args, app.Services, AdminCommands.ReadPassword, Console.Out);
}

await Startup.RequireHookAsync(app.Services);

app.Use((context, next) =>
{
    context.RequestServices.GetRequiredService<TrustedNetworks>().Notice(context);
    return next(context);
});
app.UseForwardedHeaders();
app.Use((context, next) =>
{
    // A proxy may not say so, or not be believed. The cookies would then be sent without encryption as well.
    if (context.RequestServices.GetRequiredService<IOptions<AppOptions>>().Value.IsForPublicHttps(context.Request))
    {
        context.Request.Scheme = Uri.UriSchemeHttps;
    }

    return next(context);
});
app.UseSecurityHeaders();
app.UseExceptionHandler("/error/500");
app.UseStatusCodePagesWithReExecute("/error/{0}");
app.Use((context, next) =>
{
    // git and agents read the status code itself; an HTML page would only get in their way.
    if ((context.Request.Path.Value!.Contains(".git/", StringComparison.OrdinalIgnoreCase) || context.Request.Path.StartsWithSegments(McpEndpoints.Path)
            || context.Request.Path.StartsWithSegments(StatusEndpoint.Path + "/repos"))
        && context.Features.Get<IStatusCodePagesFeature>() is { } statusPages)
    {
        statusPages.Enabled = false;
    }

    return next(context);
});
app.UseStaticFiles();
app.Use((context, next) =>
{
    // Some proxies keep whatever ends like a picture or a style sheet, and a file's address in a repository may end like
    // that too. Nothing from here on, not even a redirect to the login page, may be given to someone else.
    context.Response.Headers.CacheControl = "private, no-cache";
    return next(context);
});
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", async (AppDbContext db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct) ? Results.Ok() : Results.StatusCode(StatusCodes.Status503ServiceUnavailable));
app.MapGitHttp();
app.MapMcp();
app.MapStatuses();
app.MapRazorPages();

app.Run();
return 0;

public partial class Program;
