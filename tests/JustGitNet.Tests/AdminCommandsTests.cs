using System.Diagnostics;
using System.Text;
using JustGitNet.Accounts;

namespace JustGitNet.Tests;

public class AdminCommandsTests(AppFixture app) : IClassFixture<AppFixture>
{
    private readonly StringWriter _output = new();

    private Task<int> Run(string[] args, params string?[] passwords)
    {
        var answers = new Queue<string?>(passwords);
        return AdminCommands.RunAsync(args, app.Services, _ => answers.Dequeue(), _output);
    }

    private async Task<LoginStatus> Login(string name, string password) =>
        (await app.WithServiceAsync((AccountService a) => a.LoginAsync(name, password, null))).Status;

    [Fact]
    public async Task Create_adds_an_admin()
    {
        Assert.Equal(0, await Run(["admin", "create", "kurucu"], "parola-12345", "parola-12345"));

        var result = await app.WithServiceAsync((AccountService a) => a.LoginAsync("kurucu", "parola-12345", null));
        Assert.True(result.User!.IsAdmin);
        Assert.Contains(app.DataPath, _output.ToString());
        Assert.DoesNotContain("parola-12345", _output.ToString());
    }

    [Fact]
    public async Task Create_stops_when_the_passwords_differ()
    {
        Assert.Equal(1, await Run(["admin", "create", "farkli"], "parola-12345", "parola-54321"));
        Assert.Equal(LoginStatus.Failed, await Login("farkli", "parola-12345"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("kisa")]
    public async Task Create_reports_an_unusable_password(string? password)
    {
        Assert.Equal(1, await Run(["admin", "create", "eksik"], password, password));
    }

    [Fact]
    public async Task Reset_password_replaces_it()
    {
        await app.AddUserAsync("unutan");
        Assert.Equal(0, await Run(["admin", "reset-password", "unutan"], "yeni-parola-1", "yeni-parola-1"));
        Assert.Equal(LoginStatus.Success, await Login("unutan", "yeni-parola-1"));
    }

    [Fact]
    public async Task Reset_password_reports_an_unknown_user()
    {
        Assert.Equal(1, await Run(["admin", "reset-password", "hic-yok"], "parola-12345", "parola-12345"));
    }

    [Fact]
    public async Task Piped_password_keeps_its_turkish_letters()
    {
        const string password = "şifreğüİı123";
        var start = new ProcessStartInfo("dotnet", [typeof(AdminCommands).Assembly.Location, "admin", "create", "borulu"])
        {
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.Environment["JustGitNet__DataPath"] = app.DataPath;
        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync($"{password}\n{password}\n");
        process.StandardInput.Close();
        await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();

        Assert.Equal(0, process.ExitCode);
        Assert.Equal(LoginStatus.Success, await Login("borulu", password));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("admin", "create")]
    [InlineData("admin", "sil", "ali")]
    [InlineData("admin", "create", "ali", "parola")]
    public async Task Anything_else_prints_usage(params string[] args)
    {
        Assert.Equal(1, await Run(args));
        Assert.Contains("JustGitNet admin create", _output.ToString());
    }
}
