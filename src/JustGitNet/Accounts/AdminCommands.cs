using System.Text;
using JustGitNet.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace JustGitNet.Accounts;

/// <summary>Commands run on the server itself: creating the first admin and recovering a lost password. Backups have their own.</summary>
public static class AdminCommands
{
    private const string Usage = """
        Kullanım:
          JustGitNet admin create <kullanıcı adı>          Yönetici oluşturur.
          JustGitNet admin reset-password <kullanıcı adı>  Kullanıcının şifresini değiştirir.
          JustGitNet admin backup <dosya>                  Kullanıcıları ve repoları tek dosyaya yedekler.
          JustGitNet admin restore <dosya>                 Yedeği boş bir veri klasörüne geri yükler.
        Dosya yerine - yazılırsa yedek standart çıkışa yazılır ya da standart girişten okunur.
        """;

    public static async Task<int> RunAsync(
        string[] args, IServiceProvider services, Func<string, string?> readPassword, TextWriter output)
    {
        if (args is not ["admin", "create" or "reset-password", var username])
        {
            output.WriteLine(Usage);
            return 1;
        }

        // Running from the wrong folder would silently work on a different, empty database.
        output.WriteLine($"Veri klasörü: {services.GetRequiredService<IOptions<AppOptions>>().Value.DataPath}");

        await using var scope = services.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<AccountService>();
        int? resetId = null;
        if (args[1] == "reset-password")
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Username == username);
            if (user is null)
            {
                output.WriteLine($"Kullanıcı bulunamadı: {username}");
                return 1;
            }

            resetId = user.Id;
        }

        var password = readPassword("Şifre: ") ?? "";
        if (password != (readPassword("Şifre (tekrar): ") ?? ""))
        {
            output.WriteLine("Şifreler aynı değil.");
            return 1;
        }

        var result = resetId is { } id
            ? await accounts.ResetPasswordAsync(id, password)
            : await accounts.CreateAsync(username, password, isAdmin: true);
        if (result.Status != OpStatus.Ok)
        {
            output.WriteLine(result.Message);
            return 1;
        }

        output.WriteLine(resetId is null ? $"Yönetici oluşturuldu: {username}" : $"Şifre değiştirildi: {username}");
        return 0;
    }

    /// <summary>Reads a password without showing it, or a plain line when the input is redirected.</summary>
    public static string? ReadPassword(string prompt)
    {
        if (Console.IsInputRedirected)
        {
            return Console.ReadLine();
        }

        Console.Write(prompt);
        var password = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return password.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                password.Length = Math.Max(0, password.Length - 1);
            }
            else if (!char.IsControl(key.KeyChar))
            {
                password.Append(key.KeyChar);
            }
        }
    }
}
