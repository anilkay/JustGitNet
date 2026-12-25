using JustGitNet.Git;

namespace JustGitNet.Tests;

/// <summary>The made-up secrets are put together here, so that no tool takes this file for a leak.</summary>
public class SecretScanTests
{
    private const string Letters = "aB3dE5fG7hJ9kL2mN4pQ6rS8tU1vW3xY5zA7bC9dE2fG4hJ6kL8mN1pQ3rS5tU7vW9xY2zA4bC6dE8fG1hJ3kL5mN7pQ9rS2tU4v";
    private const string Hex = "0123456789abcdef";

    private static string Some(int length) => Letters[..length];

    public static TheoryData<string, string> Secrets => new()
    {
        { "GitHub token'ı", "ghp" + "_" + Some(36) },
        { "GitHub token'ı", "github" + "_pat_" + Some(22) + "_" + Some(59) },
        { "GitLab token'ı", "glpat" + "-" + Some(20) },
        { "AWS erişim anahtarı", "AKI" + "A" + "Q3EGR5T7UVWXYZ2B" },
        { "Google API anahtarı", "AIz" + "a" + Some(35) },
        { "OpenAI anahtarı", "sk-proj" + "-" + Some(30) + "T3Blbk" + "FJ" + Some(30) },
        { "Anthropic anahtarı", "sk-ant" + "-api03-" + Some(93) },
        { "Stripe anahtarı", "sk" + "_live_" + Some(24) },
        { "Slack token'ı", "xoxb" + "-123456789012-123456789012-" + Some(24) },
        { "Slack webhook adresi", "https://hooks.slack" + ".com/services/T0123ABCD/B0123ABCD/" + Some(24) },
        { "npm token'ı", "npm" + "_" + Some(36) },
        { "PyPI token'ı", "pypi" + "-AgEIcHlwaS5vcmc" + Some(70) },
        { "SendGrid anahtarı", "SG" + "." + Some(22) + "." + Some(43) },
        { "Telegram bot token'ı", "123456789" + ":AA" + Some(33) },
        { "Hugging Face token'ı", "hf" + "_" + "abcdefghijklmnopqrstuvwxyzABCDEFGH" },
        { "DigitalOcean token'ı", "dop" + "_v1_" + Hex + Hex + Hex + Hex },
        { "Azure depolama anahtarı", "AccountKey" + "=" + Some(86) + "==" },
        { "JustGitNet token'ı", "jgn" + "_" + Some(40) },
    };

    [Theory]
    [MemberData(nameof(Secrets))]
    public void Known_kinds_are_found_wherever_they_stand_in_a_line(string kind, string secret)
    {
        foreach (var line in new[] { secret, $"key = \"{secret}\";", $"KEY={secret}", $"  - {secret} # not", $"https://ali:{secret}@example.com/" })
        {
            Assert.Equal([kind], SecretPatterns.Find(line));
        }
    }

    [Theory]
    [MemberData(nameof(Secrets))]
    public void Parts_of_something_longer_are_not_secrets(string kind, string secret)
    {
        Assert.NotEmpty(kind);
        Assert.Empty(SecretPatterns.Find("x" + secret));
        Assert.Empty(SecretPatterns.Find(secret.AsSpan(0, secret.Length - 12)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("var password = Read();")]
    [InlineData("git clone https://example.com/ali/proje.git")]
    [InlineData("AKIAIOSFODNN7EXAMPLE")]
    [InlineData("ghp_xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx")]
    [InlineData("jgn_0000000000000000000000000000000000000000")]
    [InlineData("Authorization: Bearer jgn_...")]
    public void Ordinary_lines_and_examples_are_left_alone(string line) => Assert.Empty(SecretPatterns.Find(line));

    // ---- Changes, as git prints them ----

    private static readonly string Token = "jgn" + "_" + Some(40);
    private static readonly string KeyStart = "-----" + "BEGIN RSA PRIV" + "ATE KEY-----";
    private static readonly string KeyBody = Some(64);

    private static IReadOnlyList<SecretFinding> Scan(string text)
    {
        var scan = new SecretScan();
        scan.ReadAsync(new StringReader(text.ReplaceLineEndings("\n"))).GetAwaiter().GetResult();
        return scan.Findings;
    }

    [Fact]
    public void Place_of_a_secret_is_named()
    {
        var found = Scan($"""
            commit 1111111111111111111111111111111111111111

            diff --git a/eski.txt b/eski.txt
            index 1..2 100644
            --- a/eski.txt
            +++ b/eski.txt
            @@ -3 +3,2 @@
            -{Token}
            +merhaba
            +{Token}
            @@ -10,0 +12 @@
            +{Token}
            commit 2222222222222222222222222222222222222222

            diff --git a/klasör/yeni dosya.txt b/klasör/yeni dosya.txt
            new file mode 100644
            --- /dev/null
            +++ b/klasör/yeni dosya.txt{"\t"}
            @@ -0,0 +1 @@
            +{Token}
            \ No newline at end of file
            """);

        Assert.Equal(
            [
                new SecretFinding(new('1', 40), "eski.txt", 4, "JustGitNet token'ı"),
                new SecretFinding(new('1', 40), "eski.txt", 12, "JustGitNet token'ı"),
                new SecretFinding(new('2', 40), "klasör/yeni dosya.txt", 1, "JustGitNet token'ı"),
            ],
            found);
    }

    [Fact]
    public void Only_what_a_merge_adds_itself_counts()
    {
        var found = Scan($"""
            commit 1111111111111111111111111111111111111111

            diff --cc a.txt
            index 1,2..3
            --- a/a.txt
            +++ b/a.txt
            @@@ -1,1 -1,1 +5,3 @@@
            - eski
             -diger
            ++bir
            ++{Token}
            """);

        Assert.Equal([new SecretFinding(new('1', 40), "a.txt", 6, "JustGitNet token'ı")], found);
    }

    [Fact]
    public void Lines_that_look_like_headers_do_not_confuse_it()
    {
        var found = Scan($"""
            commit 1111111111111111111111111111111111111111

            diff --git a/a.txt b/a.txt
            --- a/a.txt
            +++ b/a.txt
            @@ -1 +1,3 @@
            --- a/x
            +++ b/baska.txt
            +@@ -1 +99 @@
            +{Token}
            """);

        Assert.Equal([new SecretFinding(new('1', 40), "a.txt", 3, "JustGitNet token'ı")], found);
    }

    [Fact]
    public void Private_key_counts_only_with_its_content()
    {
        string Added(params string[] lines) =>
            $"commit {new string('1', 40)}\n\ndiff --git a/k b/k\n--- a/k\n+++ b/k\n@@ -0,0 +1,{lines.Length} @@\n" + string.Concat(lines.Select(l => $"+{l}\n"));

        SecretFinding[] key = [new(new('1', 40), "k", 1, "Özel anahtar")];
        Assert.Equal(key, Scan(Added(KeyStart, KeyBody, KeyBody)));
        Assert.Equal(key, Scan(Added("    " + KeyStart, "    " + KeyBody)));
        Assert.Equal(key, Scan(Added(KeyStart, "Proc-Type: 4,ENCRYPTED", "DEK-Info: AES-128-CBC,00", "", KeyBody)));
        Assert.Equal(key, Scan(Added($"\"private_key\": \"{KeyStart}\\n{KeyBody}\\n\"")));
        Assert.Empty(Scan(Added(KeyStart)));
        Assert.Empty(Scan(Added($"if (line == \"{KeyStart}\")", "{", "    " + KeyBody[..20])));
        Assert.Empty(Scan(Added(KeyStart, "...", KeyBody)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65_500)]
    [InlineData(65_536)]
    [InlineData(200_000)]
    public void Secret_in_a_very_long_line_is_found_once(int before)
    {
        var line = new string(' ', before) + Token + new string(' ', 70_000);
        var text = $"commit {new string('1', 40)}\n\ndiff --git a/k b/k\n--- a/k\n+++ b/k\n@@ -0,0 +1,2 @@\n+bir\n+{line}\n+{Token}\n";

        Assert.Equal([2, 3], Scan(text).Select(f => f.Line));
    }
}
