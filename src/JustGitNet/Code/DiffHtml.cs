using System.Net;
using System.Text;
using JustGitNet.Git;

namespace JustGitNet.Code;

/// <summary>The lines of a change as HTML: coloured, and with a mark on the part of a line that is different.</summary>
public static class DiffHtml
{
    public static IReadOnlyList<string> Of(FileDiff file)
    {
        var html = (DiffHighlighter.ToHtml(file) ?? file.Lines.Select(line => Highlighter.Encode(line.Text))).ToArray();
        for (var i = 0; i < file.Lines.Count;)
        {
            var removed = CountFrom(i, DiffLineKind.Removed);
            var added = CountFrom(i + removed, DiffLineKind.Added);
            for (var pair = 0; pair < Math.Min(removed, added); pair++)
            {
                var (before, after) = (i + pair, i + removed + pair);
                if (Compare(file.Lines[before].Text, file.Lines[after].Text) is var (old, @new))
                {
                    html[before] = Mark(html[before], old);
                    html[after] = Mark(html[after], @new);
                }
            }

            i += Math.Max(removed + added, 1);
        }

        return html;

        int CountFrom(int start, DiffLineKind kind) => file.Lines.Skip(start).TakeWhile(line => line.Kind == kind).Count();
    }

    /// <summary>
    /// What is left of each line without the beginning and the end that both have, in whole words. Null if that is most of it:
    /// then it is another line, and a mark would only disturb.
    /// </summary>
    public static (Range Old, Range New)? Compare(string before, string after)
    {
        var shorter = Math.Min(before.Length, after.Length);
        var start = 0;
        while (start < shorter && before[start] == after[start])
        {
            start++;
        }

        while (start > 0 && (IsInWord(before, start) || IsInWord(after, start)))
        {
            start--;
        }

        var end = 0;
        while (end < shorter - start && before[^(end + 1)] == after[^(end + 1)])
        {
            end++;
        }

        while (end > 0 && (IsInWord(before, before.Length - end) || IsInWord(after, after.Length - end)))
        {
            end--;
        }

        var same = CountInk(before.AsSpan(0, start)) + CountInk(before.AsSpan(before.Length - end));
        return same * 2 < Math.Max(CountInk(before), CountInk(after)) ? null : (start..(before.Length - end), start..(after.Length - end));
    }

    /// <summary>Whether the place before this character is no place to cut.</summary>
    private static bool IsInWord(string text, int at) =>
        at > 0 && at < text.Length && (IsOfWord(text[at - 1]) && IsOfWord(text[at]) || char.IsLowSurrogate(text[at]));

    private static bool IsOfWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static int CountInk(ReadOnlySpan<char> text)
    {
        var count = 0;
        foreach (var c in text)
        {
            count += char.IsWhiteSpace(c) ? 0 : 1;
        }

        return count;
    }

    /// <summary>Marks characters of the text that this HTML shows. It has only text and spans, as Highlighter writes them.</summary>
    private static string Mark(string html, Range part)
    {
        var (from, to) = (part.Start.Value, part.End.Value);
        if (from == to)
        {
            return html;
        }

        var result = new StringBuilder(html.Length + 64);
        var isOpen = false;
        void Set(bool open)
        {
            if (open != isOpen)
            {
                result.Append(open ? "<span class=\"changed\">" : "</span>");
                isOpen = open;
            }
        }

        var at = 0; // in the text
        for (var i = 0; i < html.Length;)
        {
            var isTag = html[i] == '<';
            var length = isTag ? html.IndexOf('>', i) - i + 1 : html[i] == '&' ? html.IndexOf(';', i) - i + 1 : 1;

            // A mark ends before a tag and begins again after it, so that none is closed inside another.
            Set(!isTag && at >= from && at < to);
            result.Append(html, i, length);
            at += isTag ? 0 : length == 1 ? 1 : WebUtility.HtmlDecode(html.Substring(i, length)).Length;
            i += length;
        }

        Set(false);
        return result.ToString();
    }
}
