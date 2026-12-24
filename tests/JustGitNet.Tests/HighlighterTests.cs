using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using JustGitNet.Code;

namespace JustGitNet.Tests;

public partial class HighlighterTests
{
    /// <summary>The coloured text with its marks written short: "class A" becomes "‹k class› ‹t A›".</summary>
    private static string Mark(Language language, string text) =>
        WebUtility.HtmlDecode(SpanPattern().Replace(string.Join('\n', Highlighter.ToHtml(text.Split('\n'), language)!), "‹$1 $2›"));

    [Theory]
    [InlineData("Main.java", "Java")]
    [InlineData("a.b.CS", "C#")]
    [InlineData("betik.py", "Python")]
    [InlineData("App.tsx", "TypeScript")]
    [InlineData("site.css", "CSS")]
    [InlineData("App.csproj", "XML")]
    [InlineData("index.html", "HTML")]
    [InlineData("Index.cshtml", "Razor")]
    [InlineData("Dockerfile", "Dockerfile")]
    [InlineData("Containerfile", "Dockerfile")]
    [InlineData("Dockerfile.dev", "Dockerfile")]
    [InlineData("Makefile", "Makefile")]
    [InlineData("docker-compose.yml", "YAML")]
    [InlineData("package.json", "JSON")]
    [InlineData("app.container", "INI")]
    [InlineData("README.md", "Markdown")]
    [InlineData("java", null)]
    [InlineData("notlar.txt", null)]
    [InlineData("LICENSE", null)]
    [InlineData("tuhaf.", null)]
    [InlineData("", null)]
    public void A_name_tells_the_language(string name, string? language) => Assert.Equal(language, Language.Of(name, "")?.Name);

    [Theory]
    [InlineData("deploy", "#!/usr/bin/env bash", "Shell")]
    [InlineData("deploy", "#!/bin/sh -e", "Shell")]
    [InlineData("calis", "#!/usr/bin/env python3", "Python")]
    [InlineData("calis", "#!/usr/bin/env -S node --no-warnings", "JavaScript")]
    [InlineData("veri", "<?xml version=\"1.0\"?>", "XML")]
    [InlineData("ceviri.ts", "<?xml version=\"1.0\"?>", "XML")]
    [InlineData("calis", "#!", null)]
    [InlineData("calis", "#!/bin/bilinmeyen", null)]
    [InlineData("calis", "python", null)]
    public void The_first_line_tells_it_when_the_name_does_not(string name, string first, string? language) =>
        Assert.Equal(language, Language.Of(name, first)?.Name);

    [Theory]
    [InlineData("java", "Java")]
    [InlineData("C#", "C#")]
    [InlineData("cs", "C#")]
    [InlineData("bash", "Shell")]
    [InlineData("console", "Shell")]
    [InlineData("JS", "JavaScript")]
    [InlineData("yaml", "YAML")]
    [InlineData("golang", "Go")]
    [InlineData("bilinmeyen", null)]
    [InlineData("", null)]
    public void A_code_block_may_name_it(string name, string? language) => Assert.Equal(language, Language.Named(name)?.Name);

    [Theory]
    [InlineData("Java", "public class A extends B { int x = 0x1F; }",
        "‹k public› ‹k class› ‹t A› ‹k extends› ‹t B› { ‹k int› x = ‹n 0x1F›; }")]
    [InlineData("Java", "@Override void f() { return; } // son", "‹f @Override› ‹k void› ‹f f›() { ‹k return›; } ‹c // son›")]
    [InlineData("Java", "/* a\n * \"b\" */ x = \"c\\\"d\" + 'e';", "‹c /* a›\n‹c  * \"b\" */› x = ‹s \"c\\\"d\"› + ‹s 'e'›;")]
    [InlineData("Java", "s = \"\"\"\n  \"a\" // b\n  \"\"\"; return", "s = ‹s \"\"\"›\n‹s   \"a\" // b›\n‹s   \"\"\"›; ‹k return›")]
    [InlineData("Java", "a = \"kapanmamış\nreturn", "a = ‹s \"kapanmamış›\n‹k return›")]
    [InlineData("Java", "new Foo(null, true, 1.5e-3f, x.class)", "‹k new› ‹t Foo›(‹n null›, ‹n true›, ‹n 1.5e-3f›, x.class)")]
    [InlineData("Java", "sınıf classic _int int8", "sınıf classic _int int8")]
    [InlineData("C#", "var p = @\"C:\\\" + 1;", "‹k var› p = ‹s @\"C:\\\"› + ‹n 1›;")]
    [InlineData("C#", "$\"{a[\"b\"]} {{\" + x", "‹s $\"{a[\"b\"]} {{\"› + x")]
    [InlineData("C#", "\"\"\"\"\n\"\"\" a\n\"\"\"\" + 1", "‹s \"\"\"\"›\n‹s \"\"\" a›\n‹s \"\"\"\"› + ‹n 1›")]
    [InlineData("C#", "#region A\n1..2", "‹k #region› ‹t A›\n‹n 1›..‹n 2›")]
    [InlineData("JavaScript", "a = `x ${b(`y`)} \n z` + 1", "a = ‹s `x ${b(`y`)} ›\n‹s  z`› + ‹n 1›")]
    [InlineData("JavaScript", "x.replace(/[/\"']/g, 1) / 2 / 3", "x.‹f replace›(‹s /[/\"']/g›, ‹n 1›) / ‹n 2› / ‹n 3›")]
    [InlineData("Python", "@app.get\ndef f(x): # a\n  '''b\n  c''' if x is None else 1", "‹f @app›.get\n‹k def› ‹f f›(x): ‹c # a›\n  ‹s '''b›\n‹s   c'''› ‹k if› x ‹k is› ‹n None› ‹k else› ‹n 1›")]
    [InlineData("Shell", "if [ $# -gt 0 ]; then echo \"$(cat \"a b\")\" # x\nfi", "‹k if› [ $# -gt ‹n 0› ]; ‹k then› echo ‹s \"$(cat \"a b\")\"› ‹c # x›\n‹k fi›")]
    [InlineData("Shell", "cat <<'SON' > a\nit's if\nSON\ndone", "cat <<‹s 'SON'› > a\n‹s it's if›\n‹s SON›\n‹k done›")]
    [InlineData("Shell", "echo $HOME ${A} 'x\\'", "echo ‹t $HOME› ‹t ${A}› ‹s 'x\\'›")]
    [InlineData("Rust", "fn f<'a>(x: &'a str) -> char { 'x' }", "‹k fn› f<'a>(x: &'a ‹k str›) -> ‹k char› { ‹s 'x'› }")]
    [InlineData("Rust", "/* a /* b */ c */ r#\"a\"b\"# 1", "‹c /* a /* b */ c */› ‹s r#\"a\"b\"#› ‹n 1›")]
    [InlineData("SQL", "select 'it''s' FROM t -- x", "‹k select› ‹s 'it''s'› ‹k FROM› t ‹c -- x›")]
    [InlineData("Lua", "--[[ a\nb ]] x = 1 -- c", "‹c --[[ a›\n‹c b ]]› x = ‹n 1› ‹c -- c›")]
    [InlineData("JSON", "{ \"a\": \"b\", \"c\" : [1, -2.5, true] }", "{ ‹f \"a\"›: ‹s \"b\"›, ‹f \"c\"› : [‹n 1›, -‹n 2.5›, ‹n true›] }")]
    [InlineData("YAML", "# a\non: true\n- name: don't stop # b\n  url: http://x#y", "‹c # a›\n‹f on›: ‹n true›\n- ‹f name›: don't stop ‹c # b›\n  ‹f url›: http://x#y")]
    [InlineData("YAML", "run: |\n  a: 1\n\n  # b\nc: 2", "‹f run›: |\n‹s   a: 1›\n\n‹s   # b›\n‹f c›: ‹n 2›")]
    [InlineData("INI", "[Unit]\n; a\nKey=http://x;y\nn = 5", "‹t [Unit]›\n‹c ; a›\n‹f Key›=http://x;y\n‹f n› = ‹n 5›")]
    [InlineData("TOML", "a.b = \"\"\"x\n[c]\"\"\" # d", "‹f a.b› = ‹s \"\"\"x›\n‹s [c]\"\"\"› ‹c # d›")]
    [InlineData("Dockerfile", "FROM a:1 AS b\nrun echo from \"x\"", "‹k FROM› a:‹n 1› AS b\n‹k run› echo from ‹s \"x\"›")]
    [InlineData("XML", "<!-- a\nb --><a:b c=\"d>\" e='f'/>g &amp; h</a:b>", "‹c <!-- a›\n‹c b -->›<‹t a:b› ‹f c›=‹s \"d>\"› ‹f e›=‹s 'f'›/>g ‹n &amp;› h</‹t a:b›>")]
    [InlineData("HTML", "<script>let a = '<b>';</script><p>let</p>", "<‹t script›>‹k let› a = ‹s '<b>'›;</‹t script›><‹t p›>let</‹t p›>")]
    [InlineData("HTML", "<style>a { color: red }</style>", "<‹t style›>‹t a› { ‹f color›: red }</‹t style›>")]
    [InlineData("Razor", "@if (a < b) {<a class=\"@(x ? \"y\" : \"z\")\">c</a>} @* d *@", "‹k @if› (a < b) {<‹t a› ‹f class›=‹s \"@(x ? \"y\" : \"z\")\"›>c</‹t a›>} ‹c @* d *@›")]
    [InlineData("CSS", ".a:hover, b > #c { color: #fff; margin: 0 1.5rem; }", "‹t .a›‹k :hover›, ‹t b› > ‹t #c› { ‹f color›: ‹n #fff›; ‹f margin›: ‹n 0› ‹n 1.5rem›; }")]
    [InlineData("CSS", "@media (min-width: 5px) { a:hover { b: url(x) } } /* c */", "‹k @media› (min-width: ‹n 5px›) { ‹t a›‹k :hover› { ‹f b›: ‹f url›(x) } } ‹c /* c */›")]
    [InlineData("Markdown", "# a\nb `c` don't\n```\n# d\n```\n## e", "‹k # a›\nb ‹s `c`› don't\n‹s ```›\n‹s # d›\n‹s ```›\n‹k ## e›")]
    public void Code_gets_its_colours(string language, string text, string expected) => Assert.Equal(expected, Mark(Language.Named(language)!, text));

    /// <summary>Beginnings without an end, and everything that means something in some language.</summary>
    private static readonly string[] Pieces =
    [
        "<", ">", "&", "\"", "'", "`", "\"\"\"", "'''", "/*", "*/", "//", "#", "--", "--[[", "<!--", "-->", "{", "}", "${", "$(", "(", ")", "[", "]", "\\",
        "\n", "\n\n", " ", "\t", "\r", "@", "@\"", "$\"", "r#\"", "R\"(", "<<EOF", "=begin", "```", "|", ":", ";", "=", "-", "/", "a", "class", "A", "0x", "1.",
        ".", "ş", "😀", "\ud83d", "\0", "&lt;", "</script>", "<script>", "<style>", "<a b=", "@(", "@*", "<![CDATA[", "<span class=\"hl-k\">", "key: |", "#{", "!", "%",
    ];

    [Fact]
    public void Colours_never_change_the_text_or_add_anything_else()
    {
        var random = new Random(20261225);
        foreach (var language in Language.All)
        {
            for (var round = 0; round < 300; round++)
            {
                var lines = string.Concat(Enumerable.Range(0, random.Next(1, 40)).Select(_ => Pieces[random.Next(Pieces.Length)])).Split('\n');
                var html = Highlighter.ToHtml(lines, language)!;
                Assert.Equal(lines.Length, html.Count);
                foreach (var (line, coloured) in lines.Zip(html))
                {
                    var plain = SpanPattern().Replace(coloured, "$2");
                    Assert.DoesNotContain('<', plain);
                    Assert.DoesNotContain('>', plain);
                    Assert.Equal(WebUtility.HtmlDecode(Highlighter.Encode(line)), WebUtility.HtmlDecode(plain));
                }
            }
        }
    }

    [Fact]
    public void No_text_takes_long()
    {
        // Each of these makes a careless reader look at the rest of the text again and again.
        string[] seeds = ["<", "\"", "'", "`", "/*", "/a", "${", "`${", "$(", "\"$(", "(", "{", "a:", "a ", "<a ", "<a b=\"@(", "<!-", "&a", "<<A ", "r#", "key: |\n ", "#", "\"\"\"", "'''\n", "-", ".a", "$\"{", "\\", "@"];
        foreach (var language in Language.All)
        {
            foreach (var seed in seeds)
            {
                // In lines just short enough to be coloured.
                var line = string.Concat(Enumerable.Repeat(seed.Replace("\n", ""), Highlighter.MaxLineLength / seed.Length));
                var lines = Enumerable.Repeat(line, 100_000 / line.Length).ToArray();
                var clock = Stopwatch.StartNew();
                Assert.NotNull(Highlighter.ToHtml(lines, language));
                Assert.True(clock.ElapsedMilliseconds < 1000, $"{language.Name} {seed}: {clock.ElapsedMilliseconds} ms");
            }
        }
    }

    [Fact]
    public void Lines_no_person_wrote_stay_plain()
    {
        Assert.Null(Highlighter.ToHtml(["int a;", new string('x', Highlighter.MaxLineLength + 1)], Language.Named("Java")!));
        Assert.Equal([], Highlighter.ToHtml([], Language.Named("Java")!)!);
    }

    [GeneratedRegex("<span class=\"hl-([a-z])\">([^<>]*)</span>")]
    private static partial Regex SpanPattern();
}
