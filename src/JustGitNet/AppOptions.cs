namespace JustGitNet;

/// <summary>Settings from the "JustGitNet" configuration section. Every one of them has a working default.</summary>
public sealed class AppOptions
{
    public const string Section = "JustGitNet";

    /// <summary>Holds all persistent data. A relative path is resolved against the content root.</summary>
    public string DataPath { get; set; } = "justgitnet-data";

    public string GitPath { get; set; } = "git";

    public long MaxPushBytes { get; set; } = 2147483648;

    /// <summary>How long a client may stay silent in the middle of a request before git is stopped.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Base of the clone addresses shown to users. When empty, it is taken from the request.</summary>
    public string? PublicUrl { get; set; }

    /// <summary>The address users see, without a slash at the end.</summary>
    public string AddressFor(HttpRequest request) =>
        string.IsNullOrWhiteSpace(PublicUrl) ? $"{request.Scheme}://{request.Host}" : PublicUrl.Trim().TrimEnd('/');

    /// <summary>Whether the request is for the address users see, and that one is HTTPS.</summary>
    public bool IsForPublicHttps(HttpRequest request) =>
        Uri.TryCreate(PublicUrl?.Trim(), UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps
        && address.Authority.Equals(request.Host.Value, StringComparison.OrdinalIgnoreCase);

    /// <summary>Networks whose forwarded headers are believed. Empty means loopback only.</summary>
    public string[] TrustedProxyNetworks { get; set; } = [];

    /// <summary>Private networks the server may call when a user names an address there, for a webhook or another git server.</summary>
    public string[] AllowedPrivateNetworks { get; set; } = [];

    public string DatabasePath => Path.Combine(DataPath, "app.db");

    public string ReposPath => Path.Combine(DataPath, "repos");

    /// <summary>Holds the hook that git runs before it accepts a push.</summary>
    public string HooksPath => Path.Combine(DataPath, "hooks");

    public string KeysPath => Path.Combine(DataPath, "keys");
}
