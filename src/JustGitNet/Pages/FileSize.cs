using System.Globalization;

namespace JustGitNet.Pages;

public static class FileSize
{
    // Written out, because the image has no data about languages.
    private static readonly NumberFormatInfo Turkish = new() { NumberDecimalSeparator = "," };

    public static string Format(long bytes) => bytes switch
    {
        < 1024 => string.Create(Turkish, $"{bytes} bayt"),
        < 1024 * 1024 => string.Create(Turkish, $"{bytes / 1024.0:0.#} KB"),
        < 1024 * 1024 * 1024 => string.Create(Turkish, $"{bytes / (1024.0 * 1024):0.#} MB"),
        _ => string.Create(Turkish, $"{bytes / (1024.0 * 1024 * 1024):0.#} GB"),
    };
}
