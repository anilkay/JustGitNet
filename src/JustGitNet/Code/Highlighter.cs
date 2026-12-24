using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;

namespace JustGitNet.Code;

/// <summary>
/// Colours code. It knows words, texts, comments and numbers, not what the code means, so that it can do many languages and
/// copes with code that is wrong or cut off. Whoever may push writes this text: it is encoded, and the only tags in the
/// result are the ones written here.
/// </summary>
public static class Highlighter
{
    /// <summary>No person writes longer lines. Colours would not help there, and only cost time.</summary>
    public const int MaxLineLength = 5000;

    private static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    public static string Encode(string text) => Encoder.Encode(text);

    /// <summary>The lines as HTML, one for one, or null if they are better left plain.</summary>
    public static IReadOnlyList<string>? ToHtml(IReadOnlyList<string> lines, Language language)
    {
        if (lines.Any(line => line.Length > MaxLineLength))
        {
            return null;
        }

        var marks = Scanner.Read(string.Join('\n', lines), language);
        var result = new List<string>(lines.Count);
        var html = new StringBuilder();
        var next = 0;
        var start = 0; // of the line, in the whole text
        foreach (var line in lines)
        {
            html.Clear();
            var at = 0;
            for (; next < marks.Count && marks[next].Start < start + line.Length; next++)
            {
                var from = Math.Max(0, marks[next].Start - start);
                var to = Math.Min(line.Length, marks[next].End - start);
                if (to > from)
                {
                    html.Append(Encode(line[at..from])).Append("<span class=\"hl-").Append(marks[next].Kind).Append("\">").Append(Encode(line[from..to])).Append("</span>");
                    at = to;
                }

                if (marks[next].End > start + line.Length)
                {
                    break; // It goes on in the next line.
                }
            }

            result.Add(html.Append(Encode(line[at..])).ToString());
            start += line.Length + 1;
        }

        return result;
    }
}
