using System.Net;
using System.Text.RegularExpressions;
using JustGitNet.Code;
using JustGitNet.Git;

namespace JustGitNet.Tests;

public sealed partial class DiffHighlighterTests
{
    private static FileDiff Diff(string path, params string[] patch) =>
        Assert.Single(CommitDiff.Parse($"1\t1\t{path}\n\ndiff --git a/{path} b/{path}\n--- a/{path}\n+++ b/{path}\n{string.Join('\n', patch)}\n", isIncomplete: false).Files);

    private static string C(string text) => $"<span class=\"hl-c\">{text}</span>";

    [GeneratedRegex("<span class=\"hl-[a-z]\">|</span>")]
    private static partial Regex Colours();

    [Fact]
    public void Colours_every_line_and_keeps_its_text()
    {
        var diff = Diff("src/a.cs", "@@ -1,3 +1,3 @@ class <x>", " int a = 1; // <b>", "-return \"&\";", "+return null;", " }", "\\ No newline at end of file");
        var html = DiffHighlighter.ToHtml(diff)!;
        Assert.Equal(diff.Lines.Select(l => l.Text), html.Select(h => WebUtility.HtmlDecode(Colours().Replace(h, ""))));
        Assert.Contains(C("// &lt;b&gt;"), html[1]);
        Assert.Contains("<span class=\"hl-k\">return</span>", html[2]);
        Assert.Contains("<span class=\"hl-k\">return</span>", html[3]);
        Assert.Equal("@@ -1,3 &#x2B;1,3 @@ class &lt;x&gt;", html[0]);
    }

    [Fact]
    public void What_was_removed_does_not_colour_what_came_after()
    {
        // Only the old text has the beginning of a comment.
        var html = DiffHighlighter.ToHtml(Diff("a.java", "@@ -1,3 +1,3 @@", "-/* eski", "+// yeni", " int a;", " int b; /* x */"))!;
        Assert.Equal(C("/* eski"), html[1]);
        Assert.Contains("<span class=\"hl-k\">int</span>", html[3]);

        // And the other way round: the line looks as it does now.
        html = DiffHighlighter.ToHtml(Diff("a.java", "@@ -1,3 +1,3 @@", "-// eski", "+/* yeni", " int a;", " int b; */"))!;
        Assert.Equal(C("int a;"), html[3]);
    }

    [Fact]
    public void A_part_can_begin_inside_a_comment()
    {
        var html = DiffHighlighter.ToHtml(Diff("a.cs", "@@ -7,3 +7,3 @@", " for if while", "-eski */ int a;", "+yeni */ int b;", " int c;", "@@ -50,2 +50,3 @@", "  * for if", "+ * while", "  * do", "@@ -90 +91,2 @@", " a * b", "+int d; /* x */"))!;
        Assert.Equal(C("for if while"), html[1]);
        Assert.StartsWith(C("eski */"), html[2]);
        Assert.StartsWith(C("yeni */"), html[3]);
        Assert.Contains("<span class=\"hl-k\">int</span>", html[4]);
        Assert.Contains(C(" * while"), html[7]);
        Assert.DoesNotContain("hl-c", html[10]);
        Assert.Contains("<span class=\"hl-k\">int</span>", html[11]);
    }

    [Theory]
    [InlineData("notlar.txt")]
    [InlineData("bilinmeyen")]
    public void A_file_in_no_known_language_stays_plain(string path) => Assert.Null(DiffHighlighter.ToHtml(Diff(path, "@@ -1 +1 @@", "-int a;", "+int b;")));

    [Fact]
    public void The_first_line_tells_the_language_of_a_script() =>
        Assert.NotNull(DiffHighlighter.ToHtml(Diff("calistir", "@@ -1,2 +1,2 @@", " #!/usr/bin/env python3", "-x = 1", "+x = 2")));

    [Fact]
    public void Lines_that_are_far_too_long_stay_plain() =>
        Assert.Null(DiffHighlighter.ToHtml(Diff("a.js", "@@ -1 +1 @@", "-var a;", "+" + new string('x', Highlighter.MaxLineLength + 1))));
}
