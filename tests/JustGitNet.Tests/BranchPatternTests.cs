using JustGitNet.Access;
using JustGitNet.Data;

namespace JustGitNet.Tests;

public class BranchPatternTests
{
    [Theory]
    [InlineData("main")]
    [InlineData("release/*")]
    [InlineData("*")]
    [InlineData("özellik/*")]
    [InlineData("rel*")]
    [InlineData("release/1.0")]
    public void Accepts(string pattern) => Assert.True(BranchPattern.IsValid(pattern));

    [Theory]
    [InlineData("")]
    [InlineData("a*b")]
    [InlineData("**")]
    [InlineData("a b")]
    [InlineData("a..b")]
    [InlineData("/x")]
    [InlineData("x/")]
    [InlineData("a//b")]
    [InlineData(".a")]
    [InlineData("a/.b")]
    [InlineData("a.")]
    [InlineData("a.lock")]
    [InlineData("-a")]
    [InlineData("a~1")]
    [InlineData("a^")]
    [InlineData("a:b")]
    [InlineData("a?")]
    [InlineData("a[b")]
    [InlineData("a\\b")]
    [InlineData("a@{b")]
    [InlineData("@")]
    [InlineData("a\nb")]
    [InlineData("refs/heads/main")]
    public void Rejects(string pattern) => Assert.False(BranchPattern.IsValid(pattern));

    [Fact]
    public void Rejects_overlong_pattern() => Assert.False(BranchPattern.IsValid(new string('a', 201)));

    [Theory]
    [InlineData("release/1.0", "release/1.0")]
    [InlineData("release/2", "release/*")]
    [InlineData("release/1.0.1", "release/*")]
    [InlineData("dev", "*")]
    [InlineData("RELEASE/2", "release/*")]
    public void Most_specific_rule_wins(string branch, string expected)
    {
        BranchRule[] rules = [Rule("*"), Rule("release/*"), Rule("release/1.0")];
        Assert.Equal(expected, BranchPattern.FindBest(rules, branch)!.Pattern);
        Assert.Equal(expected, BranchPattern.FindBest(rules.Reverse(), branch)!.Pattern);
    }

    [Fact]
    public void Case_does_not_escape_a_rule() => Assert.Equal("main", BranchPattern.FindBest([Rule("main")], "MAIN")!.Pattern);

    [Fact]
    public void No_rule_no_match()
    {
        Assert.Null(BranchPattern.FindBest([], "main"));
        Assert.Null(BranchPattern.FindBest([Rule("main"), Rule("release/*")], "maintenance"));
        Assert.Null(BranchPattern.FindBest([Rule("release/*")], "release"));
    }

    private static BranchRule Rule(string pattern) => new() { Pattern = pattern };
}
