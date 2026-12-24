namespace JustGitNet.Code;

/// <summary>Languages in which the beginning of a line decides what it is.</summary>
internal sealed partial class Scanner
{
    /// <summary>Reads what stands at the beginning of a line; true if it moved on.</summary>
    private bool BeginLine()
    {
        var before = _at;
        switch (_language.Grammar)
        {
            case Grammar.Yaml: BeginYaml(); break;
            case Grammar.Settings: BeginSetting(); break;
            case Grammar.Markdown: BeginMarkdown(); break;
            case Grammar.Makefile: BeginRule(); break;
        }

        return _at > before;
    }

    private int AfterSpaces(int at)
    {
        while (Peek(at) is ' ' or '\t')
        {
            at++;
        }

        return at;
    }

    private void BeginYaml()
    {
        var line = _at;
        var at = AfterSpaces(_at);
        if (Peek(at) is '\n' or '\0' or '#' && _blockIndent < 0)
        {
            return;
        }

        if (_blockIndent >= 0)
        {
            if (Peek(at) is '\n' or '\0')
            {
                return;
            }

            if (at - line > _blockIndent)
            {
                Take(EndOfLine(at), 's');
                return;
            }

            _blockIndent = -1;
        }

        while (Peek(at) == '-' && Peek(at + 1) == ' ')
        {
            at = AfterSpaces(at + 1);
        }

        var name = at;
        if (Peek(at) is not ('"' or '\'' or '#' or '{' or '[' or '|' or '>' or '&' or '*' or '!'))
        {
            while (at < name + MaxLook && Peek(at) is not ('\n' or '\0') && !(Peek(at) == ':' && Peek(at + 1) is ' ' or '\n' or '\r' or '\0') && !(Peek(at) == '#' && Peek(at - 1) == ' '))
            {
                at++;
            }

            if (Peek(at) == ':' && at > name)
            {
                _at = name;
                Take(at, 'f');
                _at++;
                _previous = ':';
                at = _at;
            }
            else
            {
                at = name;
            }
        }

        // "|" and ">" begin a text of several lines. It is indented further than its name.
        at = AfterSpaces(at);
        if (Peek(at) is '|' or '>')
        {
            at++;
            while (Peek(at) is '+' or '-' || char.IsAsciiDigit(Peek(at)))
            {
                at++;
            }

            if (Peek(AfterSpaces(at)) is '\n' or '\0' or '#')
            {
                _blockIndent = name - line;
                _at = at;
            }
        }
    }

    private void BeginSetting()
    {
        var at = AfterSpaces(_at);
        var end = Math.Min(EndOfLine(at), at + MaxLook);
        if (_language.LineComments.Any(open => Has(open, at)))
        {
            _at = at;
            Take(EndOfLine(at), 'c');
        }
        else if (Peek(at) == '[')
        {
            var close = _text.LastIndexOf(']', end - 1, end - at);
            var hash = _text.IndexOf('#', at, end - at);
            close = hash > 0 && close > hash ? _text.LastIndexOf(']', hash, hash - at) : close;
            if (close > at)
            {
                _at = at;
                Take(close + 1, 't');
            }
        }
        else if (_text.AsSpan(at, end - at).IndexOfAny('=', ':') is var mark and > 0)
        {
            var name = _text.AsSpan(at, mark).TrimEnd().Length;
            _at = at;
            Take(at + name, 'f');
            _at = at + mark + 1;
            _previous = '=';
        }
    }

    private void BeginMarkdown()
    {
        var at = AfterSpaces(_at);
        var marks = at;
        while (Peek(marks) == '#')
        {
            marks++;
        }

        if (marks > at && marks - at <= 6 && Peek(marks) is ' ' or '\n' or '\0')
        {
            _at = at;
            Take(EndOfLine(at), 'k');
            return;
        }

        if (!Has("```", at) && !Has("~~~", at))
        {
            return;
        }

        var fence = _text.Substring(at, 3);
        var line = EndOfLine(at) + 1;
        while (line < _end && !Has(fence, AfterSpaces(line)))
        {
            line = EndOfLine(line) + 1;
        }

        _at = at;
        Take(line < _end ? EndOfLine(line) : _end, 's');
    }

    /// <summary>"target: what it needs"</summary>
    private void BeginRule()
    {
        var line = _text.AsSpan(_at, Math.Min(MaxLook, EndOfLine(_at) - _at));
        var colon = line.IndexOf(':');
        if (colon > 0 && line[0] is not ('\t' or ' ' or '#') && Peek(_at + colon + 1) != '=' && line[..colon].IndexOfAny('=', '"') < 0)
        {
            Take(_at + colon, 'f');
        }
    }
}
