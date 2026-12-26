using System.Net;
using System.Text;
using JustGitNet.Git;

namespace JustGitNet.Outside;

/// <summary>A repository on another server. Without a token it is asked for as anyone could.</summary>
public sealed record RemoteRepo(Uri Address, string? Username, string? Token)
{
    /// <summary>Most servers take any name with a token.</summary>
    public const string DefaultUsername = "oauth2";

    /// <summary>A token in the address would end up in lists of processes and in error messages.</summary>
    public static (RemoteRepo? Repo, string? Error) Parse(string? address, string? username, string? token)
    {
        (username, token) = (username?.Trim(), token?.Trim());

        // Azure DevOps shows its clone addresses with a name in them. A name is no secret, unlike what may follow a colon.
        if (Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var typed) && typed.UserInfo is { Length: > 0 } name && !name.Contains(':'))
        {
            address = new UriBuilder(typed) { UserName = "" }.Uri.AbsoluteUri;
            username = string.IsNullOrEmpty(username) ? Uri.UnescapeDataString(name) : username;
        }

        var (uri, error) = OutsideGuard.Parse(address);
        return uri is null ? (null, error)
            : uri.Query.Length > 0 || uri.Fragment.Length > 0 ? (null, "Adres, git clone'da yazdığınız adres olmalı.")
            : (username + token).Any(char.IsControl) || username?.Contains(':') == true || (username + token).Length > 1000 ? (null, "Kullanıcı adı ya da token geçersiz.")
            : (new RemoteRepo(uri, string.IsNullOrEmpty(username) ? DefaultUsername : username, string.IsNullOrEmpty(token) ? null : token), null);
    }
}

/// <summary>Runs git commands that talk to another server, which may be anyone's.</summary>
public sealed class RemoteGit(GitRunner git, OutsideGuard guard)
{
    /// <summary>For the whole of a command. A server that sends a little now and then would never be too slow for git.</summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromHours(3);

    private const string TooSlow = "The time limit was reached.";

    /// <summary>The address goes where the arguments have a null.</summary>
    public async Task<GitResult> RunAsync(RemoteRepo remote, IReadOnlyList<string?> args, CancellationToken ct = default)
    {
        var address = remote.Address;
        var host = address.IdnHost;
        var ip = await guard.ResolveAsync(address.Scheme, host, ct);
        List<(string Key, string Value)> settings =
        [
            // A server could send git on to a place that was not checked. This also closes "http-alternates", which do the same.
            ("http.followRedirects", "false"),
            ("http.proxy", ""),
            ("credential.helper", ""),

            // A connection that is as good as dead.
            ("http.lowSpeedLimit", "100"),
            ("http.lowSpeedTime", "60"),
        ];
        if (!IPAddress.TryParse(host, out _))
        {
            // git would ask for the name again, and could get another answer.
            settings.Add(("http.curloptResolve", $"{host}:{address.Port}:{ip}"));
        }

        if (remote.Token is { } token)
        {
            settings.Add(("http.extraHeader", "Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{remote.Username}:{token}"))));
        }

        // Other users of the machine can read the arguments of a process, but not its environment.
        var environment = new Dictionary<string, string>
        {
            ["GIT_ALLOW_PROTOCOL"] = address.Scheme,
            ["GIT_ASKPASS"] = "",
            ["GIT_CONFIG_COUNT"] = $"{settings.Count}",
        };
        foreach (var (index, (key, value)) in settings.Index())
        {
            environment[$"GIT_CONFIG_KEY_{index}"] = key;
            environment[$"GIT_CONFIG_VALUE_{index}"] = value;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeLimit);
        try
        {
            return await git.RunAsync([.. args.Select(arg => arg ?? address.AbsoluteUri)], limit.Token, environment: environment);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new GitResult(-1, "", TooSlow);
        }
    }

    /// <summary>What to tell the user. git's own words stay in the log: they are English and full of addresses.</summary>
    public static string Explain(string error)
    {
        bool Has(params string[] texts) => texts.Any(text => error.Contains(text, StringComparison.OrdinalIgnoreCase));
        return Has(TooSlow) ? "Karşı sunucu çok yavaş, bu yüzden bırakıldı."
            : Has("redirect", "error: 30") ? "Adres başka yere yönlendiriyor. Tarayıcıda açıp son adresi yazın."
            : Has("could not read Username", "could not read Password", "Authentication failed", "error: 401", "error: 403", "error: 404", "not found") ? "Repo bulunamadı ya da bu token ile açılmıyor."
            : Has("SSL", "certificate") ? "Karşı sunucuyla güvenli bağlantı kurulamadı (sertifika)."
            : Has("Could not resolve", "Failed to connect", "Could not connect", "Connection refused", "timed out", "too slow", "Connection reset") ? "Karşı sunucuya bağlanılamadı."
            : Has("not valid: is this a git repository", "does not appear to be a git repository") ? "Bu adreste bir git reposu yok."
            : "Karşı sunucu git isteğini tamamlamadı.";
    }
}
