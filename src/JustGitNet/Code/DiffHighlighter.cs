using JustGitNet.Git;

namespace JustGitNet.Code;

/// <summary>
/// Colours the lines of a change. What was before and what came after are two texts that share lines, so each is read by
/// itself. Of both only parts are known, and each part begins somewhere in the file: perhaps in the middle of a comment.
/// </summary>
public static class DiffHighlighter
{
    /// <summary>For each line its HTML, or null if the file is better left plain. Notes are only encoded.</summary>
    public static IReadOnlyList<string>? ToHtml(FileDiff file)
    {
        var name = file.Path[(file.Path.LastIndexOf('/') + 1)..];
        var first = file.Lines.FirstOrDefault(line => line.New == 1 || line.New is null && line.Old == 1)?.Text ?? "";
        if (file.IsBinary || Language.Of(name, first) is not { } language)
        {
            return null;
        }

        var html = new string?[file.Lines.Count];
        for (var start = 0; start < file.Lines.Count;)
        {
            if (file.Lines[start].Kind == DiffLineKind.Note)
            {
                html[start] = Highlighter.Encode(file.Lines[start++].Text);
                continue;
            }

            // "No line break at the end" can stand between the lines of one part.
            var end = start;
            while (end < file.Lines.Count && !(file.Lines[end].Kind == DiffLineKind.Note && file.Lines[end].Text.StartsWith("@@", StringComparison.Ordinal)))
            {
                end++;
            }

            var part = Enumerable.Range(start, end - start).ToList();
            foreach (var other in new[] { DiffLineKind.Added, DiffLineKind.Removed })
            {
                // Lines that both have look as they do after the change, so that part comes last.
                var side = part.Where(i => file.Lines[i].Kind != other && file.Lines[i].Kind != DiffLineKind.Note).ToList();
                if (Colour([.. side.Select(i => file.Lines[i].Text)], language) is not { } coloured)
                {
                    return null;
                }

                foreach (var (at, i) in side.Index())
                {
                    html[i] = coloured[at];
                }
            }

            foreach (var i in part.Where(i => file.Lines[i].Kind == DiffLineKind.Note))
            {
                html[i] = Highlighter.Encode(file.Lines[i].Text);
            }

            start = end;
        }

        return html!;
    }

    private static IReadOnlyList<string>? Colour(List<string> lines, Language language)
    {
        if (lines.Count == 0)
        {
            return [];
        }

        // A comment that began above is opened again in a line of its own, which is taken away afterwards.
        return FindOpenComment(lines, language) is { } open
            ? Highlighter.ToHtml([open, .. lines], language)?.Skip(1).ToList()
            : Highlighter.ToHtml(lines, language);
    }

    /// <summary>
    /// The sign that begins the comment these lines are in, or null. They are in one if it ends before another begins, or
    /// if they start as the lines of a long comment usually do in languages with "/*".
    /// </summary>
    private static string? FindOpenComment(List<string> lines, Language language)
    {
        foreach (var (open, close) in language.BlockComments.Where(c => c.Open != c.Close))
        {
            foreach (var line in lines)
            {
                var (opens, closes) = (line.IndexOf(open, StringComparison.Ordinal), line.IndexOf(close, StringComparison.Ordinal));
                if (closes >= 0 && (opens < 0 || closes < opens))
                {
                    return open;
                }

                if (opens >= 0)
                {
                    break;
                }
            }

            if (open == "/*" && lines.Find(line => !string.IsNullOrWhiteSpace(line))?.TrimStart() is { } first && (first == "*" || first.StartsWith("* ", StringComparison.Ordinal)))
            {
                return open;
            }
        }

        return null;
    }
}
