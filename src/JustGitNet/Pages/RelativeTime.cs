using System.Globalization;

namespace JustGitNet.Pages;

public static class RelativeTime
{
    public static string Format(DateTimeOffset value, DateTimeOffset now)
    {
        var age = now - value;
        return age.TotalMinutes < 1 ? "az önce"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} dakika önce"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours} saat önce"
            : age.TotalDays < 2 ? "dün"
            : age.TotalDays < 30 ? $"{(int)age.TotalDays} gün önce"
            : value.UtcDateTime.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
    }
}
