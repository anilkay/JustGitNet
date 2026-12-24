using System.Net;
using System.Text.RegularExpressions;
using JustGitNet.Code;
using JustGitNet.Git;

namespace JustGitNet.Tests;

public sealed class DiffHtmlTests
{
    private static string[] Render(string path, params string[] patch)
    {
        var file = Assert.Single(CommitDiff.Parse($"1\t1\t{path}\n\ndiff --git a/{path} b/{path}\n--- a/{path}\n+++ b/{path}\n{string.Join('\n', patch)}\n", isIncomplete: false).Files);
        var html = DiffHtml.Of(file);

        // Whatever is marked, the text stays the same.
        Assert.Equal(file.Lines.Select(l => l.Text), html.Select(h => WebUtility.HtmlDecode(Regex.Replace(h, "<.*?>", ""))));
        Assert.All(html, h => Assert.Equal(Regex.Count(h, "<span "), Regex.Count(h, "</span>")));
        return [.. html];
    }

    [Theory]
    [InlineData("int count = 1;", "int count = 2;", "1", "2")]
    [InlineData("var total1 = a;", "var total2 = a;", "total1", "total2")]
    [InlineData("Call(a, b);", "Call(a, b, c);", "", ", c")]
    [InlineData("    return x;", "        return x;", "", "    ")]
    [InlineData("aa aa", "aa aa aa", "", " aa")]
    [InlineData("yüz 😀 var", "yüz 😁 var", "😀", "😁")]
    [InlineData("aynı", "aynı", "", "")]
    public void Finds_the_part_that_changed(string before, string after, string old, string @new)
    {
        var (a, b) = DiffHtml.Compare(before, after)!.Value;
        Assert.Equal((old, @new), (before[a], after[b]));
    }

    [Theory]
    [InlineData("if (a) { return; }", "throw new Exception();")]
    [InlineData("", "yeni satır")]
    [InlineData("x", "y")]
    public void Different_lines_get_no_mark(string before, string after) => Assert.Null(DiffHtml.Compare(before, after));

    [Fact]
    public void Marks_and_colours_go_together()
    {
        var html = Render("a.cs", "@@ -1,2 +1,2 @@", "-var a = Read(\"x\"); // ilk <b> 😀 &", "+var a = Read(\"x\"); // son <b> 😀 &", " int b;");
        Assert.Contains("<span class=\"hl-c\">// <span class=\"changed\">ilk</span> &lt;b&gt; ", html[1]);
        Assert.Contains("<span class=\"hl-c\">// <span class=\"changed\">son</span> &lt;b&gt; ", html[2]);
        Assert.DoesNotContain("changed", html[3]);

        // One that covers coloured words and what is between them.
        html = Render("a.cs", "@@ -1 +1 @@", "-Start(first, second, third);", "+Start(first, new int[1], second, third);");
        Assert.DoesNotContain("changed", html[1]);
        Assert.Equal("new int[1], ", WebUtility.HtmlDecode(string.Concat(Regex.Matches(html[2], "<span class=\"changed\">(.*?)</span>").Select(m => m.Groups[1].Value))));
    }

    [Fact]
    public void Lines_are_compared_one_by_one_within_a_block()
    {
        var html = Render("a.txt", "@@ -1,3 +1,5 @@", "-bir iki <1>", "-üç dört <1>", "+bir iki <2>", "+üç dört <2>", "+beş", " son", "+tek başına");
        Assert.Equal(["bir iki &lt;<span class=\"changed\">1</span>&gt;", "üç dört &lt;<span class=\"changed\">1</span>&gt;"], html[1..3]);
        Assert.Equal(["bir iki &lt;<span class=\"changed\">2</span>&gt;", "üç dört &lt;<span class=\"changed\">2</span>&gt;", "beş", "son", "tek başına"], html[3..]);
    }
}
