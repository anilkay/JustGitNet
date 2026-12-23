using System.Text;
using JustGitNet;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Git;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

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

services.AddSingleton(TimeProvider.System);
services.AddSingleton<GitRunner>();
services.AddSingleton<LoginThrottle>();
services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
services.AddScoped<AccountService>();

var app = builder.Build();
await Startup.InitializeAsync(app.Services);

if (isAdminCommand)
{
    Console.OutputEncoding = Encoding.UTF8;
    return await AdminCommands.RunAsync(args, app.Services, AdminCommands.ReadPassword, Console.Out);
}

app.Run();
return 0;

public partial class Program;
