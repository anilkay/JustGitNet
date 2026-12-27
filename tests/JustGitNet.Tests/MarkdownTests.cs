using System.Diagnostics;
using JustGitNet.Web;

namespace JustGitNet.Tests;

public class MarkdownTests
{
    private static string Render(string text) => Markdown.ToHtml(
            text.ReplaceLineEndings("\n"),
            link: address => address.Contains("javascript", StringComparison.OrdinalIgnoreCase) ? null : address,
            image: address => address.Contains(':') ? null : "raw/" + address)
        .Replace("\n", "");

    [Theory]
    [InlineData("# Başlık", "<h2 id=\"başlık\">Başlık</h2>")]
    [InlineData("## Son ##", "<h3 id=\"son\">Son</h3>")]
    [InlineData("Üst\n===\nalt", "<h2 id=\"üst\">Üst</h2><p>alt</p>")]
    [InlineData("#etiket", "<p>#etiket</p>")]
    [InlineData("# A `b` c!\n# a b c", "<h2 id=\"a-b-c\">A <code>b</code> c!</h2><h2 id=\"a-b-c-1\">a b c</h2>")]
    [InlineData("bir\niki\n\nüç", "<p>biriki</p><p>üç</p>")]
    [InlineData("bir  \niki\\\nüç", "<p>bir<br>iki<br>üç</p>")]
    [InlineData("**kalın** *eğik* __k__ _e_ ~~çizik~~", "<p><strong>kalın</strong> <em>eğik</em> <strong>k</strong> <em>e</em> <del>çizik</del></p>")]
    [InlineData("***ikisi*** **a *b***", "<p><strong><em>ikisi</em></strong> <strong>a <em>b</em></strong></p>")]
    [InlineData("snake_case_name 2 * 3 * 4 *açık", "<p>snake_case_name 2 * 3 * 4 *açık</p>")]
    [InlineData("`a*b*<c>` ``x`y``", "<p><code>a*b*&lt;c&gt;</code> <code>x`y</code></p>")]
    [InlineData("\\*yıldız\\* \\<b>", "<p>*yıldız* &lt;b&gt;</p>")]
    [InlineData("---", "<hr>")]
    [InlineData("> a\n> b\nc\n\nd", "<blockquote><p>abc</p></blockquote><p>d</p>")]
    [InlineData("```cs\n<b>\n\n  x\n```\nson", "<pre tabindex=\"0\"><code>&lt;b&gt;  x</code></pre><p>son</p>")]
    [InlineData("```java title=x\nint a; // <b>\n```", "<pre tabindex=\"0\"><code><span class=\"hl-k\">int</span> a; <span class=\"hl-c\">// &lt;b&gt;</span></code></pre>")]
    [InlineData("``` {.js}\n1\n```\n\n~~~ bilinmeyen\nint\n~~~", "<pre tabindex=\"0\"><code><span class=\"hl-n\">1</span></code></pre><pre tabindex=\"0\"><code>int</code></pre>")]
    [InlineData("```\nkapanmayan", "<pre tabindex=\"0\"><code>kapanmayan</code></pre>")]
    [InlineData("    girintili\n\nson", "<pre tabindex=\"0\"><code>girintili</code></pre><p>son</p>")]
    [InlineData("- a\n- b\n  - c\n- d", "<ul><li>a</li><li>b<ul><li>c</li></ul></li><li>d</li></ul>")]
    [InlineData("- a\n\n- b", "<ul><li><p>a</p></li><li><p>b</p></li></ul>")]
    [InlineData("3. a\n4. b\n   ```\n   x\n   ```", "<ol start=\"3\"><li>a</li><li>b<pre tabindex=\"0\"><code>x</code></pre></li></ol>")]
    [InlineData("- [ ] a\n- [x] b", "<ul><li class=\"task\"><input type=\"checkbox\" disabled> a</li><li class=\"task\"><input type=\"checkbox\" disabled checked> b</li></ul>")]
    [InlineData("yıl\n1986. güzeldi", "<p>yıl1986. güzeldi</p>")]
    [InlineData("- a\n\nb", "<ul><li>a</li></ul><p>b</p>")]
    public void Common_markdown_is_understood(string text, string html) => Assert.Equal(html, Render(text));

    [Theory]
    [InlineData("[a](b.md)", "<p><a href=\"b.md\">a</a></p>")]
    [InlineData("[**a** [x]](b(1).md \"başlık\")", "<p><a href=\"b(1).md\"><strong>a</strong> [x]</a></p>")]
    [InlineData("[a](<b c.md>)", "<p><a href=\"b c.md\">a</a></p>")]
    [InlineData("[a][1] [1] [yok]\n\n[1]: https://example.com/x \"t\"", "<p><a href=\"https://example.com/x\">a</a> <a href=\"https://example.com/x\">1</a> [yok]</p>")]
    [InlineData("<https://example.com/a_b_c> (https://example.com/x).", "<p><a href=\"https://example.com/a_b_c\">https://example.com/a_b_c</a> (<a href=\"https://example.com/x\">https://example.com/x</a>).</p>")]
    [InlineData("![resim](a.png)", "<p><img src=\"raw/a.png\" alt=\"resim\" loading=\"lazy\"></p>")]
    [InlineData("![rozet](https://example.com/a.svg)", "<p><a href=\"https://example.com/a.svg\">rozet</a></p>")]
    [InlineData("[![rozet](https://example.com/a.svg)](b)", "<p><a href=\"b\">rozet</a></p>")]
    [InlineData("<p align=\"center\"><img alt='x' src=\"a.png\"><br/>yazı</p>", "<p><img src=\"raw/a.png\" alt=\"x\" loading=\"lazy\"><br>yazı</p>")]
    [InlineData("<!-- gizli\n# değil -->\nson <!-- x --> söz", "<p>son  söz</p>")]
    public void Links_and_pictures_get_their_addresses(string text, string html) => Assert.Equal(html, Render(text));

    [Fact]
    public void Tables_are_understood()
    {
        Assert.Equal(
            "<div class=\"table\" tabindex=\"0\"><table><thead><tr><th>A</th><th class=\"center\">B</th><th class=\"right\">C|D</th></tr></thead>"
            + "<tbody><tr><td>1</td><td class=\"center\"><code>2</code></td></tr></tbody></table></div><p>son</p>",
            Render("| A | B | C\\|D |\n|---|:-:|--:|\n| 1 | `2` |\n\nson"));
        Assert.Equal("<p>a | b</p><hr>", Render("a | b\n\n---"));
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<img src=x onerror=alert(1)>")]
    [InlineData("<img src='x\" onerror=\"alert(1)'>")]
    [InlineData("<svg/onload=alert(1)>")]
    [InlineData("[a](javascript:alert(1))")]
    [InlineData("[a](&#106;avascript:alert(1))")]
    [InlineData("[a](\" onclick=\"alert(1))")]
    [InlineData("[a](<\" onclick=\"alert(1)>)")]
    [InlineData("![\" onerror=\"alert(1)](a.png)")]
    [InlineData("# \" onclick=\"alert(1)")]
    [InlineData("&lt;script&gt;alert(1)&lt;/script&gt;")]
    [InlineData("&amp;lt;script&amp;gt;")]
    [InlineData("`<script>`")]
    [InlineData("```\n</code></pre><script>\n```")]
    [InlineData("```html\n</code></pre><script>\"</span>\" onclick=\"x\n```")]
    [InlineData("<scr<script>ipt>alert(1)</script>")]
    [InlineData("<\nscript>x")]
    [InlineData("[r]: \"onclick=alert(1)\n\n[r]")]
    [InlineData("| <script> | b |\n|---|---|\n| <script> | <b onclick=x> |")]
    public void Nothing_in_the_text_becomes_a_tag_or_an_attribute(string text)
    {
        // Every tag that comes out has to be one that this renderer writes, with nothing else in it.
        const string value = "\"[^\"<>]*\"";
        var known = new System.Text.RegularExpressions.Regex(
            $"</?(p|h[2-6]|code|em|strong|del|table|thead|tbody|tr|th|td|div|a|ul|li)>|<br>|<h[2-6] id={value}>|<a href={value}>|<pre tabindex=\"0\">|</pre>|<span class=\"hl-[a-z]\">|</span>"
            + $"|<div class=\"table\" tabindex=\"0\">|<img src={value} alt={value} loading=\"lazy\">");
        var html = Render(text);
        Assert.DoesNotContain("<", known.Replace(html, ""));
        Assert.DoesNotMatch("(?i)href=\"[^\"]*javascript", html);
    }

    [Theory]
    [InlineData("[")]
    [InlineData("![")]
    [InlineData("[a](")]
    [InlineData("*a ")]
    [InlineData("**a *b ")]
    [InlineData("_a")]
    [InlineData("`` ` ")]
    [InlineData("<a ")]
    [InlineData("<!--")]
    [InlineData("(")]
    [InlineData("[a](((")]
    [InlineData("\\")]
    [InlineData(">")]
    [InlineData("> ")]
    [InlineData("- ")]
    [InlineData("1. a\n")]
    [InlineData("- a\n\n")]
    [InlineData("|a")]
    [InlineData("a|b\n-|-\n")]
    [InlineData("#")]
    [InlineData("~~~\n")]
    [InlineData("[a]: b\n")]
    [InlineData("https://")]
    [InlineData("a\n")]
    public void Strange_input_ends_soon(string piece)
    {
        var text = string.Concat(Enumerable.Repeat(piece, 256 * 1024 / piece.Length));
        var watch = Stopwatch.StartNew();
        var html = Render(text);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
        Assert.True(html.Length < 64 * 1024 * 1024, $"{html.Length}");
    }

    /// <summary>Marks that nothing closes: each of them would look for its end through the text that follows.</summary>
    [Theory]
    [InlineData("[")]
    [InlineData("![")]
    [InlineData("*a ")]
    [InlineData("**a ")]
    [InlineData("~~a ")]
    [InlineData("_a ")]
    [InlineData("`a ``b ")]
    [InlineData("[`")]
    [InlineData("<!--")]
    [InlineData("<a ")]
    [InlineData("[a](")]
    public void Marks_without_an_end_cost_little(string piece)
    {
        var text = string.Concat(Enumerable.Repeat(piece, 256 * 1024 / piece.Length));
        var best = TimeSpan.MaxValue;
        for (var i = 0; i < 4; i++)
        {
            var watch = Stopwatch.StartNew();
            Render(text);
            best = watch.Elapsed < best ? watch.Elapsed : best;
        }

        Assert.True(best < TimeSpan.FromMilliseconds(150), $"{best.TotalMilliseconds} ms");
    }

    [Fact]
    public void Spaces_in_brackets_cost_little()
    {
        var text = string.Concat(Enumerable.Repeat("[a](" + new string(' ', 990) + "x ", 256));
        var watch = Stopwatch.StartNew();
        Render(text);
        Assert.True(watch.ElapsedMilliseconds < 150, $"{watch.ElapsedMilliseconds} ms");
    }

    /// <summary>A page shows many comments, and each may be written to keep the server busy.</summary>
    [Theory]
    [InlineData("*a ")]
    [InlineData("_a* ")]
    [InlineData("[`")]
    [InlineData("[a](")]
    [InlineData("<a ")]
    public void Many_such_texts_on_one_page_share_what_they_may_cost(string piece)
    {
        var text = string.Concat(Enumerable.Repeat(piece, 20_000 / piece.Length));
        var alone = new MarkdownBudget();
        Markdown.ToHtml(text, _ => null, _ => null, budget: alone);
        var page = new MarkdownBudget();
        for (var i = 0; i < 200; i++)
        {
            Markdown.ToHtml(text, _ => null, _ => null, budget: page);
        }

        Assert.True(alone.Used > 50_000, $"{alone.Used}");
        // The shared part once, the own part of each, and one step for each mark that is only passed by.
        Assert.True(page.Used < 20_000_000, $"{page.Used} for 200, {alone.Used} for one");

        // What people write needs so little that there is always enough of it.
        Assert.Equal("<p><strong>kalın</strong>, <em>eğik</em>, <code>kod</code> ve <a href=\"https://example.com/a\">bağ</a></p>",
            Markdown.ToHtml("**kalın**, *eğik*, `kod` ve [bağ](https://example.com/a)", a => a, _ => null, budget: page).Trim());
    }

    [Fact]
    public void A_long_text_keeps_its_marks()
    {
        var text = string.Concat(Enumerable.Repeat("Bir *vurgu*, **kalın**, `kod`, a * b, snake_case ve [bağ](https://example.com/a).\n", 3000));
        var html = Render(text);
        Assert.Equal((3000, 3000, 3000), (html.Split("<em>").Length - 1, html.Split("<code>").Length - 1, html.Split("<a href=").Length - 1));
    }
}
