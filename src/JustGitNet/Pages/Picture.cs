namespace JustGitNet.Pages;

/// <summary>The kinds of pictures that browsers show.</summary>
public static class Picture
{
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".avif"] = "image/avif",
        [".bmp"] = "image/bmp",
        [".gif"] = "image/gif",
        [".ico"] = "image/x-icon",
        [".jpeg"] = "image/jpeg",
        [".jpg"] = "image/jpeg",
        [".png"] = "image/png",
        [".svg"] = "image/svg+xml",
        [".webp"] = "image/webp",
    };

    /// <summary>The content type of a picture, or null if the name is not one of a picture.</summary>
    public static string? TypeOf(string name) => Types.GetValueOrDefault(name[Math.Max(name.LastIndexOf('.'), 0)..]);
}
