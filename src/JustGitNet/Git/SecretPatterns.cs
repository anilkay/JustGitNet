using System.Buffers;
using System.Text.RegularExpressions;

namespace JustGitNet.Git;

/// <summary>
/// Knows keys and tokens by their form. Only kinds that can be told for sure are here: a check that is often wrong is one that
/// people learn to skip.
/// </summary>
public static class SecretPatterns
{
    // A made-up value such as "ghp_xxxxxxxx" uses few different characters.
    private const int MinDistinct = 9;

    /// <summary>Longer than any secret here, so that none is missed where a long line is cut into pieces.</summary>
    public const int MaxLength = 400;

    private sealed record Kind(string Name, string Marker, Regex Pattern);

    private static readonly Kind[] Kinds =
    [
        Of("GitHub token'ı", "gh", "gh[pousr]_[A-Za-z0-9]{36,255}"),
        Of("GitHub token'ı", "github_pat_", "github_pat_[A-Za-z0-9]{22}_[A-Za-z0-9]{59}"),
        Of("GitLab token'ı", "glpat-", "glpat-[A-Za-z0-9_-]{20,64}"),
        Of("AWS erişim anahtarı", "AKIA", "AKIA[A-Z2-7]{16}"),
        Of("Google API anahtarı", "AIza", "AIza[A-Za-z0-9_-]{35}"),
        Of("OpenAI anahtarı", "T3BlbkFJ", "sk-[A-Za-z0-9_-]{20,120}T3BlbkFJ[A-Za-z0-9_-]{20,120}"),
        Of("Anthropic anahtarı", "sk-ant-", "sk-ant-[a-z]{3,8}[0-9]{2}-[A-Za-z0-9_-]{85,120}"),
        Of("Stripe anahtarı", "_live_", "[sr]k_live_[A-Za-z0-9]{20,150}"),
        Of("Slack token'ı", "xox", "xox[abeoprs]-(?:[0-9]+-)+[A-Za-z0-9]{20,64}"),
        Of("Slack webhook adresi", "hooks.slack.com", "https://hooks\\.slack\\.com/services/T[A-Z0-9]+/B[A-Z0-9]+/[A-Za-z0-9]{20,64}"),
        Of("npm token'ı", "npm_", "npm_[A-Za-z0-9]{36}"),
        Of("PyPI token'ı", "pypi-", "pypi-AgEIcHlwaS5vcmc[A-Za-z0-9_-]{60,300}"),
        Of("SendGrid anahtarı", "SG.", "SG\\.[A-Za-z0-9_-]{22}\\.[A-Za-z0-9_-]{43}"),
        Of("Telegram bot token'ı", ":AA", "[0-9]{8,10}:AA[A-Za-z0-9_-]{33}"),
        Of("Hugging Face token'ı", "hf_", "hf_[A-Za-z]{34}"),
        Of("DigitalOcean token'ı", "_v1_", "do[opr]_v1_[a-f0-9]{64}"),
        Of("Azure depolama anahtarı", "AccountKey=", "AccountKey=[A-Za-z0-9+/]{86}=="),
        Of("JustGitNet token'ı", "jgn_", "jgn_[A-Za-z0-9]{40}"),
    ];

    // Most lines have none of these, and this search is far quicker than the patterns.
    private static readonly SearchValues<string> Markers =
        SearchValues.Create([.. Kinds.Select(kind => kind.Marker).Distinct()], StringComparison.Ordinal);

    // In every copy of Microsoft's storage emulator, and in the documentation of AWS.
    private static readonly string[] Public = ["AccountKey=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6", "AKIAIOSFODNN7EXAMPLE"];

    private static Kind Of(string name, string marker, string pattern) => new(
        name, marker, new Regex($"(?<![A-Za-z0-9_-])(?:{pattern})(?![A-Za-z0-9_-])", RegexOptions.CultureInvariant));

    /// <summary>The kinds of secrets in a line, each of them once.</summary>
    public static IReadOnlyList<string> Find(ReadOnlySpan<char> line) => [.. FindAll(line).Select(found => found.Kind).Distinct()];

    /// <summary>Every secret in a line, with its kind.</summary>
    public static IReadOnlyList<(string Kind, string Text)> FindAll(ReadOnlySpan<char> line)
    {
        if (line.IndexOfAny(Markers) < 0)
        {
            return [];
        }

        var found = new List<(string, string)>();
        foreach (var kind in Kinds)
        {
            if (!line.Contains(kind.Marker, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var match in kind.Pattern.EnumerateMatches(line))
            {
                var text = line.Slice(match.Index, match.Length).ToString();
                if (text.Distinct().Count() >= MinDistinct && !Public.Any(known => text.StartsWith(known, StringComparison.Ordinal)))
                {
                    found.Add((kind.Name, text));
                }
            }
        }

        return found;
    }
}
