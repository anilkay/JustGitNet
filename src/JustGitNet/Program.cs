using JustGitNet;
using JustGitNet.Data;
using JustGitNet.Git;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;

services.AddOptions<AppOptions>()
    .BindConfiguration(AppOptions.Section)
    .PostConfigure<IWebHostEnvironment>((options, environment) =>
        options.DataPath = Path.GetFullPath(options.DataPath, environment.ContentRootPath));

services.AddDbContext<AppDbContext>((provider, db) =>
    db.UseSqlite($"Data Source={provider.GetRequiredService<IOptions<AppOptions>>().Value.DatabasePath}"));

services.AddDataProtection().SetApplicationName("JustGitNet");
services.AddOptions<KeyManagementOptions>().Configure<IOptions<AppOptions>, ILoggerFactory>((keys, options, loggers) =>
    keys.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(options.Value.KeysPath), loggers));

services.AddSingleton<GitRunner>();

var app = builder.Build();
await Startup.InitializeAsync(app.Services);

app.Run();

public partial class Program;
