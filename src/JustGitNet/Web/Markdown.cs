using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using System.Text.Unicode;
using JustGitNet.Code;

namespace JustGitNet.Web;

/// <summary>
/// What the texts of one page may cost together. Each has a part of its own, which is enough for what people write, so nobody can
/// use up what others need; only what goes beyond that is shared.
/// </summary>
public sealed class MarkdownBudget
{
    // For looking ahead, from all marks of a text together. When it is used up, marks are plain text.
    private const int BaseSteps = 500_000;
    private const int StepsPerCharacter = 10;

    // A long README needs well under one step per character.
    private const int OwnBaseSteps = 2000;
    private const int OwnStepsPerCharacter = 2;

    private long _shared = 10 * BaseSteps;

    /// <summary>By all texts so far.</summary>
    public long Used { get; private set; }

    /// <summary>How much a text of this length may use now.</summary>
    public long For(int length) => OwnFor(length) + Math.Min(BaseSteps + (StepsPerCharacter - OwnStepsPerCharacter) * (long)length, _shared);

    public void Use(int length, long steps)
    {
        Used += steps;
        _shared = Math.Max(0, _shared - Math.Max(0, steps - OwnFor(length)));
    }

    private static long OwnFor(int length) => OwnBaseSteps + OwnStepsPerCharacter * (long)length;
}

/// <summary>
/// Turns the Markdown that README files use into HTML: headings, lists, tables, code, quotes, links and pictures. Whoever
/// may push writes this text, so every tag in the result comes from here: HTML in the text is left out, and everything else is
/// encoded. What is not understood stays as it was typed.
/// </summary>
public sealed partial class Markdown
{
    // Nobody needs more, and without a limit a few characters could keep the server busy.
    private const int MaxBlockDepth = 8;
    private const int MaxInlineDepth = 8;
    private const int MaxSpan = 1000;
    private const int MaxColumns = 50;

    // For trying a pattern, which stops soon but is slower than looking at single characters.
    private const int StepsPerPattern = 20;

    private static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    private static string Encode(string text) => Encoder.Encode(text).Replace("&#xA;", "\n");

    private readonly Func<string, string?> _link;
    private readonly Func<string, string?> _image;
    private readonly StringBuilder _html = new();
    private readonly Dictionary<string, string> _references = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _ids = [];
    private readonly Func<string, bool>? _isUser;
    private long _steps;

    private Markdown(Func<string, string?> link, Func<string, string?> image, Func<string, bool>? isUser)
    {
        _isUser = isUser;
        _link = link;
        _image = image;
    }

    /// <summary>
    /// The two functions turn an address from the text into one for the page, or null if it must not be used. A picture
    /// without an address of its own becomes a link.
    /// </summary>
    /// <param name="isUser">Whether there is such a user, whose name stands out where it follows an "@".</param>
    /// <param name="budget">The same one for all texts of a page.</param>
    public static string ToHtml(string text, Func<string, string?> link, Func<string, string?> image, Func<string, bool>? isUser = null, MarkdownBudget? budget = null)
    {
        budget ??= new MarkdownBudget();
        var given = budget.For(text.Length);
        var markdown = new Markdown(link, image, isUser) { _steps = given };
        var lines = text.ReplaceLineEndings("\n").Split('\n').Select(ExpandIndent).ToList();
        markdown.CollectReferences(lines);
        markdown.WriteBlocks(lines, depth: 0, isTight: false);
        budget.Use(text.Length, given - markdown._steps);
        return markdown._html.ToString();
    }

    // ---- Blocks ----

    private void CollectReferences(List<string> lines)
    {
        string? fence = null;
        foreach (var line in lines)
        {
            if (fence is not null)
            {
                fence = IsFenceEnd(line, fence) ? null : fence;
            }
            else if (FenceStart(line) is { } start)
            {
                fence = start;
            }
            else if (ReferencePattern().Match(line) is { Success: true } match)
            {
                _references.TryAdd(match.Groups[1].Value.Trim(), match.Groups[2].Value);
            }
        }
    }

    private void WriteBlocks(IReadOnlyList<string> lines, int depth, bool isTight)
    {
        var paragraph = new List<string>();
        void EndParagraph()
        {
            WriteParagraph(paragraph, isTight);
            paragraph.Clear();
        }

        for (var at = 0; at < lines.Count;)
        {
            var line = lines[at];
            if (IsBlank(line))
            {
                EndParagraph();
                at++;
            }
            else if (IndentOf(line) >= 4)
            {
                if (paragraph.Count > 0)
                {
                    paragraph.Add(line);
                    at++;
                    continue;
                }

                var end = at;
                while (end < lines.Count && (IsBlank(lines[end]) || IndentOf(lines[end]) >= 4))
                {
                    end++;
                }

                WriteCode(lines.Skip(at).Take(end - at).Select(l => l.Length > 4 ? l[4..] : ""));
                at = end;
            }
            else if (FenceStart(line) is { } fence)
            {
                EndParagraph();
                var indent = IndentOf(line);
                var end = at + 1;
                while (end < lines.Count && !IsFenceEnd(lines[end], fence))
                {
                    end++;
                }

                WriteCode(lines.Skip(at + 1).Take(end - at - 1).Select(l => l[Math.Min(indent, IndentOf(l))..]), LanguageOf(line));
                at = end + 1;
            }
            else if (line.TrimStart().StartsWith("<!--", StringComparison.Ordinal))
            {
                while (at < lines.Count && !lines[at].Contains("-->", StringComparison.Ordinal))
                {
                    at++;
                }

                at++;
            }
            else if (HeadingPattern().Match(line) is { Success: true } heading)
            {
                EndParagraph();
                WriteHeading(heading.Groups[1].Length, heading.Groups[2].Value.Trim());
                at++;
            }
            else if (paragraph.Count > 0 && UnderlinePattern().Match(line) is { Success: true } underline)
            {
                WriteHeading(underline.Value.TrimStart()[0] == '=' ? 1 : 2, string.Join('\n', paragraph.Select(l => l.Trim())));
                paragraph.Clear();
                at++;
            }
            else if (IsRule(line))
            {
                EndParagraph();
                _html.Append("<hr>\n");
                at++;
            }
            else if (line.TrimStart()[0] == '>' && depth < MaxBlockDepth)
            {
                EndParagraph();
                var quoted = new List<string>();
                for (; at < lines.Count && !IsBlank(lines[at]) && (lines[at].TrimStart()[0] == '>' || !IsBlockStart(lines[at])); at++)
                {
                    var rest = lines[at].TrimStart();
                    quoted.Add(rest[0] != '>' ? rest : ExpandIndent(rest.StartsWith("> ", StringComparison.Ordinal) ? rest[2..] : rest[1..]));
                }

                _html.Append("<blockquote>\n");
                WriteBlocks(quoted, depth + 1, isTight: false);
                _html.Append("</blockquote>\n");
            }
            else if (ListItem.Parse(line) is { } item && depth < MaxBlockDepth && (paragraph.Count == 0 || item.CanInterrupt))
            {
                EndParagraph();
                at = WriteList(lines, at, item, depth);
            }
            else if (at + 1 < lines.Count && line.Contains('|') && ParseAlignments(lines[at + 1]) is { } alignments && SplitRow(line).Count == alignments.Count)
            {
                EndParagraph();
                at = WriteTable(lines, at, alignments);
            }
            else if (paragraph.Count == 0 && ReferencePattern().IsMatch(line))
            {
                at++;
            }
            else
            {
                paragraph.Add(line);
                at++;
            }
        }

        EndParagraph();
    }

    private static bool IsBlockStart(string line) =>
        IndentOf(line) < 4 && (FenceStart(line) is not null || HeadingPattern().IsMatch(line) || IsRule(line) || ListItem.Parse(line) is { CanInterrupt: true });

    private void WriteParagraph(List<string> lines, bool isTight)
    {
        // Two spaces at the end of a line ask for a line break, so they have to stay until then.
        var content = Inline(string.Join('\n', lines.Select(line => line.TrimStart())).TrimEnd());
        if (string.IsNullOrWhiteSpace(content))
        {
            return; // Empty, or nothing but HTML tags.
        }

        _html.Append(isTight ? "" : "<p>").Append(content).Append(isTight ? "\n" : "</p>\n");
    }

    private void WriteHeading(int level, string text)
    {
        var content = Inline(text);
        var plain = WebUtility.HtmlDecode(TagPattern().Replace(content, "")).Trim().ToLower(CultureInfo.InvariantCulture);
        var id = string.Concat(plain.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_')).Replace(' ', '-');
        var count = _ids[id] = _ids.GetValueOrDefault(id, -1) + 1;
        if (count > 0)
        {
            id = string.Create(CultureInfo.InvariantCulture, $"{id}-{count}");
        }

        // The page has a heading of its own above these.
        var tag = Math.Min(level + 1, 6);
        _html.Append(CultureInfo.InvariantCulture, $"<h{tag} id=\"{Encode(id)}\">{content}</h{tag}>\n");
    }

    private void WriteCode(IEnumerable<string> lines, Language? language = null)
    {
        var code = string.Join('\n', lines).TrimEnd('\n');
        var html = language is not null && Highlighter.ToHtml(code.Split('\n'), language) is { } coloured ? string.Join('\n', coloured) : Encode(code);
        _html.Append("<pre tabindex=\"0\"><code>").Append(html).Append("</code></pre>\n");
    }

    /// <summary>The first word after the marks: "```java", "``` {.java}" or "```java title=...".</summary>
    private static Language? LanguageOf(string fence) =>
        fence.Trim().TrimStart('`', '~').Split([' ', ',', '{', '}'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() is { } name
            ? Language.Named(name.TrimStart('.')) : null;

    private int WriteList(IReadOnlyList<string> lines, int at, ListItem first, int depth)
    {
        var items = new List<List<string>>();
        var isLoose = false;
        while (at < lines.Count && ListItem.Parse(lines[at]) is { } item && item.Kind == first.Kind && !IsRule(lines[at]))
        {
            var content = new List<string> { item.Text };
            var hasGap = false;
            for (at++; at < lines.Count; at++)
            {
                var line = lines[at];
                if (IsBlank(line))
                {
                    hasGap = true;
                    continue;
                }

                var isInside = IndentOf(line) >= item.Indent;
                if (!isInside && (hasGap || IsBlockStart(line) || ListItem.Parse(line) is not null))
                {
                    break;
                }

                if (hasGap)
                {
                    isLoose = true;
                    hasGap = false;
                    content.Add("");
                }

                content.Add(isInside ? line[item.Indent..] : line.TrimStart());
            }

            items.Add(content);
            isLoose |= hasGap && at < lines.Count && ListItem.Parse(lines[at])?.Kind == first.Kind;
        }

        var isOrdered = first.Number is not null;
        _html.Append(isOrdered ? "<ol" : "<ul");
        if (first.Number is > 1 or 0)
        {
            _html.Append(CultureInfo.InvariantCulture, $" start=\"{first.Number}\"");
        }

        _html.Append(">\n");
        foreach (var content in items)
        {
            var isTask = content[0].Length > 3 && content[0][0] == '[' && content[0][1] is ' ' or 'x' or 'X' && content[0][2] == ']' && content[0][3] == ' ';
            _html.Append(isTask ? "<li class=\"task\">" : "<li>");
            if (isTask)
            {
                _html.Append(content[0][1] == ' ' ? "<input type=\"checkbox\" disabled> " : "<input type=\"checkbox\" disabled checked> ");
                content[0] = content[0][4..];
            }

            WriteBlocks(content, depth + 1, isTight: !isLoose);
            _html.Append("</li>\n");
        }

        _html.Append(isOrdered ? "</ol>\n" : "</ul>\n");
        return at;
    }

    private int WriteTable(IReadOnlyList<string> lines, int at, List<string?> alignments)
    {
        void WriteRow(string line, string tag)
        {
            _html.Append("<tr>");
            foreach (var (index, cell) in SplitRow(line).Take(alignments.Count).Index())
            {
                var align = alignments[index] is { } name ? $" class=\"{name}\"" : "";
                _html.Append(CultureInfo.InvariantCulture, $"<{tag}{align}>{Inline(cell)}</{tag}>");
            }

            _html.Append("</tr>\n");
        }

        _html.Append("<div class=\"table\" tabindex=\"0\"><table>\n<thead>");
        WriteRow(lines[at], "th");
        _html.Append("</thead>\n<tbody>\n");
        for (at += 2; at < lines.Count && !IsBlank(lines[at]) && !IsBlockStart(lines[at]); at++)
        {
            WriteRow(lines[at], "td");
        }

        _html.Append("</tbody></table></div>\n");
        return at;
    }

    /// <summary>The line under a table's head, such as "|---|:-:|--:|"; null if it is something else.</summary>
    private static List<string?>? ParseAlignments(string line)
    {
        if (!line.Contains('-') || !line.Contains('|') || line.Any(c => c is not ('-' or ':' or '|' or ' ')))
        {
            return null;
        }

        var cells = SplitRow(line);
        return cells.Count > MaxColumns || cells.Any(cell => cell.Trim(':') is not { Length: > 0 } dashes || dashes.Any(c => c != '-'))
            ? null
            : cells.Select(cell => cell[^1] == ':' ? (cell[0] == ':' ? "center" : "right") : null).ToList();
    }

    private static List<string> SplitRow(string line)
    {
        var row = line.Trim();
        var cells = new List<string>();
        var cell = new StringBuilder();
        for (var i = row.StartsWith('|') ? 1 : 0; i < row.Length; i++)
        {
            if (row[i] == '\\' && i + 1 < row.Length && row[i + 1] == '|')
            {
                cell.Append(row[++i]);
            }
            else if (row[i] == '|')
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else
            {
                cell.Append(row[i]);
            }
        }

        if (!string.IsNullOrWhiteSpace(cell.ToString()))
        {
            cells.Add(cell.ToString().Trim());
        }

        return cells;
    }

    private static bool IsBlank(string line) => string.IsNullOrWhiteSpace(line);

    private static int IndentOf(string line) => line.Length - line.AsSpan().TrimStart(' ').Length;

    private static string ExpandIndent(string line)
    {
        var text = line.AsSpan().TrimStart(" \t");
        var indent = line[..(line.Length - text.Length)];
        return indent.Contains('\t') ? string.Concat(indent.Replace("\t", "    "), text) : line;
    }

    private static bool IsRule(string line)
    {
        var marks = line.Replace(" ", "");
        return IndentOf(line) < 4 && marks.Length >= 3 && marks[0] is '-' or '*' or '_' && marks.All(c => c == marks[0]);
    }

    /// <summary>The marks that open a block of code, or null.</summary>
    private static string? FenceStart(string line) => FencePattern().Match(line) is { Success: true } match ? match.Groups[1].Value : null;

    private static bool IsFenceEnd(string line, string fence)
    {
        var marks = line.Trim();
        return IndentOf(line) < 4 && marks.Length >= fence.Length && marks.All(c => c == fence[0]);
    }

    /// <summary>Indent is where the item's own text begins; lines indented that far belong to it.</summary>
    private sealed record ListItem(char Kind, int? Number, int Indent, string Text)
    {
        // "1986. What a year" in the middle of a paragraph is not a list.
        public bool CanInterrupt => Text.Length > 0 && Number is null or 1;

        public static ListItem? Parse(string line)
        {
            if (ItemPattern().Match(line) is not { Success: true } match)
            {
                return null;
            }

            var mark = match.Groups[2].Value;
            var gap = match.Groups[3].Length is >= 1 and <= 4 ? match.Groups[3].Length : 1;
            var indent = match.Groups[1].Length + mark.Length + gap;
            int? number = mark.Length > 1 ? int.Parse(mark[..^1], CultureInfo.InvariantCulture) : null;
            return new ListItem(mark[^1], number, indent, line.Length > indent ? line[indent..] : "");
        }
    }

    // ---- Text within a block ----

    private string Inline(string text) => new InlineWriter(this).Write(text, depth: 0, isInLink: false);

    private sealed class InlineWriter(Markdown owner)
    {
        public string Write(string s, int depth, bool isInLink)
        {
            var html = new StringBuilder();
            var plain = new StringBuilder();
            void EndPlain()
            {
                // Only now, so that "&amp;lt;" cannot turn into a tag on the way.
                html.Append(Encode(WebUtility.HtmlDecode(plain.ToString())));
                plain.Clear();
            }

            void Add(string piece)
            {
                EndPlain();
                html.Append(piece);
            }

            for (var i = 0; i < s.Length;)
            {
                var c = s[i];
                switch (c)
                {
                    case '\\' when i + 1 < s.Length && s[i + 1] == '\n':
                        Add("<br>\n");
                        i += 2;
                        continue;
                    case '\\' when i + 1 < s.Length && char.IsAscii(s[i + 1]) && (char.IsPunctuation(s[i + 1]) || char.IsSymbol(s[i + 1])):
                        Add(Encode(s[i + 1].ToString()));
                        i += 2;
                        continue;
                    case ' ' when string.CompareOrdinal(s, i, "  ", 0, 2) == 0:
                        var end = i;
                        while (end < s.Length && s[end] == ' ')
                        {
                            end++;
                        }

                        if (end < s.Length && s[end] == '\n')
                        {
                            Add("<br>");
                        }
                        else
                        {
                            plain.Append(' ');
                        }

                        i = end;
                        continue;
                    case '`':
                        var marks = RunLength(s, i);
                        if (FindCodeEnd(s, i, marks) is var codeEnd and > 0)
                        {
                            var code = s[(i + marks)..codeEnd].Replace('\n', ' ');
                            Add($"<code>{Encode(code.Length > 2 && code[0] == ' ' && code[^1] == ' ' ? code[1..^1] : code)}</code>");
                            i = codeEnd + marks;
                        }
                        else
                        {
                            plain.Append(c, marks);
                            i += marks;
                        }

                        continue;
                    case '!' when i + 1 < s.Length && s[i + 1] == '[' && ReadLink(s, i + 1) is var (alt, source, after):
                        Add(Picture(source, alt, isInLink));
                        i = after;
                        continue;
                    case '[' when ReadLink(s, i) is var (label, target, next):
                        var address = isInLink ? null : owner._link(target);
                        var content = depth < MaxInlineDepth ? Write(label, depth + 1, isInLink || address is not null) : Encode(label);
                        Add(address is null ? content : $"<a href=\"{Encode(address)}\">{content}</a>");
                        i = next;
                        continue;
                    case '<' when ReadTag(s, i) is var (tag, tagEnd):
                        Add(tag.StartsWith("http", StringComparison.Ordinal) ? BareLink(tag, isInLink) : Tag(tag, isInLink));
                        i = tagEnd;
                        continue;
                    case 'h' when !isInLink && (i == 0 || !char.IsLetterOrDigit(s[i - 1])) && ReadUrl(s, i) is { } url:
                        Add(BareLink(url, isInLink));
                        i += url.Length;
                        continue;
                    case '@' when owner._isUser is { } isUser && (i == 0 || !char.IsLetterOrDigit(s[i - 1]) && s[i - 1] is not ('@' or '/' or '.' or '-' or '_'))
                        && ReadUser(s, i + 1) is { Length: > 0 } user && isUser(user):
                        Add($"<strong class=\"user\">@{user}</strong>");
                        i += user.Length + 1;
                        continue;
                    case '*' or '_' or '~':
                        var run = RunLength(s, i);
                        if (ReadEmphasis(s, i, run) is var (tagName, innerStart, innerEnd, stop) && depth < MaxInlineDepth)
                        {
                            Add($"<{tagName}>{Write(s[innerStart..innerEnd], depth + 1, isInLink)}</{tagName}>");
                            i = stop;
                        }
                        else
                        {
                            plain.Append(c, run);
                            i += run;
                        }

                        continue;
                    default:
                        plain.Append(c);
                        i++;
                        continue;
                }
            }

            EndPlain();
            return html.ToString();
        }

        private string BareLink(string url, bool isInLink) =>
            !isInLink && owner._link(url) is { } address ? $"<a href=\"{Encode(address)}\">{Encode(url)}</a>" : Encode(url);

        /// <summary>A picture from elsewhere would tell its server who reads this page, so there is only a link to it.</summary>
        private string Picture(string source, string alt, bool isInLink)
        {
            var text = Encode(WebUtility.HtmlDecode(alt.Trim() is { Length: > 0 } given ? given : "görsel"));
            return owner._image(source) is { } address ? $"<img src=\"{Encode(address)}\" alt=\"{Encode(WebUtility.HtmlDecode(alt.Trim()))}\" loading=\"lazy\">"
                : !isInLink && owner._link(source) is { } link ? $"<a href=\"{Encode(link)}\">{text}</a>"
                : text;
        }

        /// <summary>Of HTML only line breaks and pictures are kept, built anew.</summary>
        private string Tag(string tag, bool isInLink)
        {
            var name = string.Concat(tag.TakeWhile(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
            if (name != "img")
            {
                return name == "br" ? "<br>" : "";
            }

            var attributes = AttributePattern().Matches(tag).DistinctBy(m => m.Groups[1].Value.ToLowerInvariant())
                .ToDictionary(m => m.Groups[1].Value.ToLowerInvariant(), m => WebUtility.HtmlDecode(m.Groups[2].Value.Trim('"', '\'')));
            return attributes.TryGetValue("src", out var source) ? Picture(source, attributes.GetValueOrDefault("alt", ""), isInLink) : "";
        }

        private static int RunLength(string s, int at)
        {
            var end = at;
            while (end < s.Length && s[end] == s[at])
            {
                end++;
            }

            return end - at;
        }

        /// <summary>How far to look for an end, which counts whether there is one or not. Nowhere if there was too much of it.</summary>
        private int LimitFor(string s, int start)
        {
            if (owner._steps <= 0)
            {
                return start;
            }

            return Math.Min(s.Length, start + MaxSpan);
        }

        private int FindCodeEnd(string s, int at, int marks)
        {
            var (start, limit) = (at + marks, LimitFor(s, at + marks));
            var end = FindCodeEnd(s, start, limit, marks);
            owner._steps -= marks + (end < 0 ? limit : end) - start;
            return end;
        }

        private static int FindCodeEnd(string s, int start, int limit, int marks)
        {
            for (var i = start; i < limit;)
            {
                if (s[i] != '`')
                {
                    i++;
                    continue;
                }

                var run = RunLength(s, i);
                if (run == marks)
                {
                    return i;
                }

                i += run;
            }

            return -1;
        }

        /// <summary>"[label](address)", "[label][name]" or "[name]", with the place after it.</summary>
        private (string Label, string Address, int End)? ReadLink(string s, int at)
        {
            var close = -1;
            var open = 0;
            var limit = LimitFor(s, at);
            for (var i = at; i < limit && close < 0; i++)
            {
                switch (s[i])
                {
                    case '\\':
                        i++;
                        break;
                    case '`' when FindCodeEnd(s, i, RunLength(s, i)) is var end and > 0:
                        i = end + RunLength(s, i) - 1;
                        break;
                    case '[':
                        open++;
                        break;
                    case ']' when --open == 0:
                        close = i;
                        break;
                }
            }

            owner._steps -= (close < 0 ? limit : close) - at;
            if (close < 0)
            {
                return null;
            }

            owner._steps -= StepsPerPattern;
            var label = s[(at + 1)..close];
            if (close + 1 < s.Length && s[close + 1] == '(' && AddressPattern().Match(s, close + 1, Math.Min(s.Length - close - 1, MaxSpan)) is { Success: true } match)
            {
                return (label, Unescape(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value), match.Index + match.Length);
            }

            if (close + 1 < s.Length && s[close + 1] == '[' && s.IndexOf(']', close + 2, Math.Min(s.Length - close - 2, MaxSpan)) is var nameEnd and > 0)
            {
                var name = s[(close + 2)..nameEnd] is { Length: > 0 } given ? given : label;
                return owner._references.TryGetValue(name.Trim(), out var named) ? (label, named, nameEnd + 1) : null;
            }

            return owner._references.TryGetValue(label.Trim(), out var address) ? (label, address, close + 1) : null;
        }

        private static string Unescape(string address) => WebUtility.HtmlDecode(EscapePattern().Replace(address, "$1"));

        /// <summary>What is between the angle brackets: a tag, a comment or an address.</summary>
        private (string Content, int End)? ReadTag(string s, int at)
        {
            if (string.CompareOrdinal(s, at, "<!--", 0, 4) == 0)
            {
                var limit = LimitFor(s, at);
                var end = s.IndexOf("-->", at, limit - at, StringComparison.Ordinal);
                owner._steps -= (end < 0 ? limit : end) - at;
                return end > 0 ? ("", end + 3) : null;
            }

            if (owner._steps <= 0)
            {
                return null;
            }

            owner._steps -= StepsPerPattern;
            var match = AngledPattern().Match(s, at, Math.Min(s.Length - at, MaxSpan));
            return match.Success ? (match.Groups[1].Value, match.Index + match.Length) : null;
        }

        private static string ReadUser(string s, int at)
        {
            var end = at;
            while (end < s.Length && (char.IsAsciiLetterLower(s[end]) || char.IsAsciiDigit(s[end]) || s[end] == '-'))
            {
                end++;
            }

            // "@ali-" at the end of a line, or "@ali@example.com".
            return end < s.Length && (char.IsLetterOrDigit(s[end]) || s[end] is '@' or '_') ? "" : s[at..end].TrimEnd('-');
        }

        private static string? ReadUrl(string s, int at)
        {
            if (string.CompareOrdinal(s, at, "http://", 0, 7) != 0 && string.CompareOrdinal(s, at, "https://", 0, 8) != 0)
            {
                return null;
            }

            var end = at;
            while (end < s.Length && end - at < MaxSpan && !char.IsWhiteSpace(s[end]) && s[end] is not ('<' or '"' or '`'))
            {
                end++;
            }

            // The end of a sentence, or a bracket around the address, is not a part of it.
            while (end > at && (s[end - 1] is '.' or ',' or ':' or ';' or '!' or '?' or '\'' or '*' or '_' or ']'
                || s[end - 1] == ')' && !s.AsSpan(at, end - at).Contains('(')))
            {
                end--;
            }

            return end - at > "https://".Length ? s[at..end] : null;
        }

        private (string Tag, int Start, int End, int Stop)? ReadEmphasis(string s, int at, int run)
        {
            var found = FindEmphasis(s, at, run, out var looked);
            owner._steps -= looked;
            return found;
        }

        private (string Tag, int Start, int End, int Stop)? FindEmphasis(string s, int at, int run, out int looked)
        {
            looked = 0;
            var mark = s[at];
            var length = Math.Min(run, 2);
            var start = at + length;
            if (at + run >= s.Length || char.IsWhiteSpace(s[at + run]) || mark == '~' && run != 2 || mark == '_' && at > 0 && char.IsLetterOrDigit(s[at - 1]))
            {
                return null;
            }

            var limit = LimitFor(s, start);
            for (var i = start; i < limit; i++)
            {
                looked = i - start;
                if (s[i] == '\\')
                {
                    i++;
                }
                else if (s[i] == '`' && FindCodeEnd(s, i, RunLength(s, i)) is var end and > 0)
                {
                    i = end + RunLength(s, i) - 1;
                }
                else if (s[i] == mark)
                {
                    // Of "**a *b***" the last two belong to the outer pair. Two in a row never end a single one.
                    var marks = RunLength(s, i);
                    var close = i + marks - length;
                    if (i > start && !char.IsWhiteSpace(s[i - 1]) && marks >= length && !(length == 1 && marks == 2)
                        && (mark != '_' || i + marks >= s.Length || !char.IsLetterOrDigit(s[i + marks])))
                    {
                        return (mark == '~' ? "del" : length == 2 ? "strong" : "em", start, close, close + length);
                    }

                    i += marks - 1;
                }
            }

            return null;
        }
    }

    [GeneratedRegex(@"^ {0,3}(#{1,6})(?: +(.*?))?(?: +#+)? *$", RegexOptions.NonBacktracking)]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"^ {0,3}(?:=+|-{2,}) *$", RegexOptions.NonBacktracking)]
    private static partial Regex UnderlinePattern();

    [GeneratedRegex(@"^ {0,3}(`{3,}|~{3,})[^`]*$", RegexOptions.NonBacktracking)]
    private static partial Regex FencePattern();

    [GeneratedRegex(@"^( {0,3})([-*+]|\d{1,9}[.)])( +|$)", RegexOptions.NonBacktracking)]
    private static partial Regex ItemPattern();

    [GeneratedRegex(@"^ {0,3}\[([^\]\[]{1,200})\]: *<?([^\s<>]+)>?(?: +[""'(].*)?$", RegexOptions.NonBacktracking)]
    private static partial Regex ReferencePattern();

    [GeneratedRegex("<[^>]*>", RegexOptions.NonBacktracking)]
    private static partial Regex TagPattern();

    /// <summary>"(address)" or "(address "title")"; an address may contain one pair of brackets.</summary>
    [GeneratedRegex(@"\G\((?>\s*)(?:<([^<>\n]*)>|((?:[^\s()\\]|\\.|\([^\s()]*\))*))(?:(?>\s+)(?:""[^""]*""|'[^']*'|\([^()]*\)))?(?>\s*)\)")]
    private static partial Regex AddressPattern();

    [GeneratedRegex(@"\\([\p{P}\p{S}])", RegexOptions.NonBacktracking)]
    private static partial Regex EscapePattern();

    [GeneratedRegex(@"\G</?((?:https?://[^\s<>]+)|(?:[A-Za-z][A-Za-z0-9-]*(?:[\s/][^<>]*)?))>")]
    private static partial Regex AngledPattern();

    [GeneratedRegex(@"\b(src|alt)\s*=\s*(""[^""]*""|'[^']*'|[^\s""'>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AttributePattern();
}
