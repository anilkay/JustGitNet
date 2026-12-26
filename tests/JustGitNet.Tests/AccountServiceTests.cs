using System.Net;
using JustGitNet.Accounts;
using JustGitNet.Data;

namespace JustGitNet.Tests;

public class AccountServiceTests(AppFixture app) : IClassFixture<AppFixture>
{
    private const string Password = "parola-12345";
    private static int _nextAddress;

    // Each test uses its own address, so tests do not share attempt counters.
    private readonly IPAddress _ip = new([198, 51, 100, (byte)Interlocked.Increment(ref _nextAddress)]);

    private Task<T> Accounts<T>(Func<AccountService, Task<T>> action) => app.WithServiceAsync(action);

    private Task<LoginResult> Login(string name, string password) => Accounts(a => a.LoginAsync(name, password, _ip));

    [Fact]
    public async Task Created_user_can_log_in()
    {
        var user = await app.AddUserAsync("giris");

        var result = await Login("giris", Password);

        Assert.Equal(LoginStatus.Success, result.Status);
        Assert.Equal(user.Id, result.User!.Id);
    }

    [Fact]
    public async Task Username_ignores_case_at_login()
    {
        var user = await app.AddUserAsync("buyukharf");
        Assert.Equal(user.Id, (await Login("BuyukHarf", Password)).User!.Id);
    }

    [Fact]
    public async Task Password_is_not_stored_in_clear()
    {
        var user = await app.AddUserAsync("ozet");
        Assert.DoesNotContain(Password, user.PasswordHash);
    }

    [Theory]
    [InlineData("Gecersiz", Password)]
    [InlineData("kisa-sifre", "123456789")]
    public async Task Invalid_input_is_rejected(string name, string password)
    {
        var result = await Accounts(a => a.CreateAsync(name, password, isAdmin: false));
        Assert.Equal(OpStatus.Invalid, result.Status);
        Assert.NotEmpty(result.Message!);
    }

    [Fact]
    public async Task Username_can_be_taken_only_once()
    {
        await app.AddUserAsync("tek");
        Assert.Equal(OpStatus.Invalid, (await Accounts(a => a.CreateAsync("tek", Password, false))).Status);
    }

    [Fact]
    public async Task Every_failure_looks_the_same()
    {
        var closed = await app.AddUserAsync("kapali");
        await app.AddUserAsync("acik");
        await Accounts(a => a.SetActiveAsync(closed.Id, false));

        var failed = new LoginResult(LoginStatus.Failed, null);
        Assert.Equal(failed, await Login("kapali", Password));
        Assert.Equal(failed, await Login("acik", "yanlis-parola"));
        Assert.Equal(failed, await Login("hic-yok", Password));
        Assert.Equal(failed, await Login("", ""));
    }

    [Fact]
    public async Task Correct_password_is_refused_while_blocked()
    {
        await app.AddUserAsync("engelli");
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(LoginStatus.Failed, (await Login("engelli", "yanlis-parola")).Status);
        }

        Assert.Equal(new LoginResult(LoginStatus.Throttled, null), await Login("engelli", Password));
    }

    [Fact]
    public async Task Successful_login_clears_failures()
    {
        await app.AddUserAsync("unutkan");
        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < 4; i++)
            {
                await Login("unutkan", "yanlis-parola");
            }

            Assert.Equal(LoginStatus.Success, (await Login("unutkan", Password)).Status);
        }
    }

    [Fact]
    public async Task Changing_the_password_needs_the_current_one()
    {
        var user = await app.AddUserAsync("degisen");

        Assert.Equal(OpStatus.Invalid, (await Accounts(a => a.ChangePasswordAsync(user.Id, "yanlis-parola", "yeni-parola-1"))).Status);
        Assert.Equal(OpStatus.Invalid, (await Accounts(a => a.ChangePasswordAsync(user.Id, Password, "kisa"))).Status);
        Assert.Equal(user.SecurityStamp, (await app.ReloadAsync(user)).SecurityStamp);

        Assert.Equal(OpStatus.Ok, (await Accounts(a => a.ChangePasswordAsync(user.Id, Password, "yeni-parola-1"))).Status);
        Assert.NotEqual(user.SecurityStamp, (await app.ReloadAsync(user)).SecurityStamp);
        Assert.Equal(LoginStatus.Failed, (await Login("degisen", Password)).Status);
        Assert.Equal(LoginStatus.Success, (await Login("degisen", "yeni-parola-1")).Status);
    }

    [Fact]
    public async Task The_current_password_cannot_be_guessed_without_end()
    {
        var user = await app.AddUserAsync("tahminci");
        for (var i = 0; i < 5; i++)
        {
            Assert.Contains("hatalı", (await Accounts(a => a.ChangePasswordAsync(user.Id, "yanlis-parola", "yeni-parola-1"))).Message);
        }

        Assert.Contains("15 dakika", (await Accounts(a => a.ChangePasswordAsync(user.Id, Password, "yeni-parola-1"))).Message);
        Assert.Equal(user.SecurityStamp, (await app.ReloadAsync(user)).SecurityStamp);
    }

    [Fact]
    public async Task Resetting_the_password_ends_sessions()
    {
        var user = await app.AddUserAsync("sifirlanan");

        Assert.Equal(OpStatus.Ok, (await Accounts(a => a.ResetPasswordAsync(user.Id, "yeni-parola-2"))).Status);

        Assert.NotEqual(user.SecurityStamp, (await app.ReloadAsync(user)).SecurityStamp);
        Assert.Equal(LoginStatus.Success, (await Login("sifirlanan", "yeni-parola-2")).Status);
    }

    [Fact]
    public async Task Deactivation_ends_sessions_and_reactivation_does_not_revive_them()
    {
        var user = await app.AddUserAsync("donen");
        await Accounts(a => a.SetActiveAsync(user.Id, false));
        await Accounts(a => a.SetActiveAsync(user.Id, true));

        Assert.NotEqual(user.SecurityStamp, (await app.ReloadAsync(user)).SecurityStamp);
        Assert.Equal(LoginStatus.Success, (await Login("donen", Password)).Status);
    }

    [Fact]
    public async Task Unknown_user_id_is_not_found()
    {
        Assert.Equal(OpStatus.NotFound, (await Accounts(a => a.ResetPasswordAsync(999999, Password))).Status);
        Assert.Equal(OpStatus.NotFound, (await Accounts(a => a.SetAdminAsync(999999, true))).Status);
        Assert.Equal(OpStatus.NotFound, (await Accounts(a => a.SetActiveAsync(999999, false))).Status);
    }
}

public class LastAdminTests(AppFixture app) : IClassFixture<AppFixture>
{
    [Fact]
    public async Task Last_active_admin_keeps_the_role_and_the_account()
    {
        Assert.False(await app.WithServiceAsync((AccountService a) => a.AnyUserAsync()));
        var first = await app.AddUserAsync("ilk", admin: true);
        var second = await app.AddUserAsync("ikinci", admin: true);
        Assert.True(await app.WithServiceAsync((AccountService a) => a.AnyUserAsync()));

        Assert.Equal(OpStatus.Ok, (await app.WithServiceAsync((AccountService a) => a.SetActiveAsync(second.Id, false))).Status);

        // The second admin is inactive and does not count.
        Assert.Equal(OpStatus.Invalid, (await app.WithServiceAsync((AccountService a) => a.SetActiveAsync(first.Id, false))).Status);
        Assert.Equal(OpStatus.Invalid, (await app.WithServiceAsync((AccountService a) => a.SetAdminAsync(first.Id, false))).Status);
        User unchanged = await app.ReloadAsync(first);
        Assert.True(unchanged is { IsAdmin: true, IsActive: true });

        await app.WithServiceAsync((AccountService a) => a.SetActiveAsync(second.Id, true));
        Assert.Equal(OpStatus.Ok, (await app.WithServiceAsync((AccountService a) => a.SetAdminAsync(first.Id, false))).Status);
    }
}
