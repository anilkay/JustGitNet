namespace JustGitNet.Code;

/// <summary>Tags, and the styles that go with them.</summary>
internal sealed partial class Scanner
{
    private bool IsRazor => _language.AtWords != '\0';

    private void ReadMarkup()
    {
        while (_at < _end)
        {
            switch (_text[_at])
            {
                case '<' when Has("<!--", _at):
                    Take(After("-->", _at + 4), 'c');
                    break;
                case '<' when Has("<![CDATA[", _at):
                    Take(After("]]>", _at), 's');
                    break;
                case '<':
                    ReadTag();
                    break;
                case '&':
                    ReadEntity();
                    break;
                case '@' when IsRazor:
                    ReadRazor();
                    break;
                default:
                    _at++;
                    break;
            }
        }
    }

    private void ReadTag()
    {
        var name = Peek(_at + 1) is '/' or '?' or '!' ? _at + 2 : _at + 1;
        var isOpening = name == _at + 1;
        if (!IsLetter(Peek(name)))
        {
            _at++;
            return;
        }

        var end = name;
        while (end < _end && (IsLetter(_text[end]) || char.IsDigit(_text[end]) || _text[end] is ':' or '-' or '.'))
        {
            end++;
        }

        _at = name;
        Take(end, 't');
        ReadAttributes();

        // The parts of a page that are in another language.
        var tag = _text.AsSpan(name, Math.Min(6, end - name));
        var inside = !_language.HasTags || !isOpening || Peek(_at - 1) != '>' || Peek(_at - 2) == '/' ? null
            : end - name == 6 && tag.Equals("script", StringComparison.OrdinalIgnoreCase) ? Language.ForScript
            : end - name == 5 && tag.Equals("style", StringComparison.OrdinalIgnoreCase) ? Language.ForStyle : null;
        if (inside is not null && _at < _end)
        {
            var close = _text.IndexOf(inside == Language.ForScript ? "</script" : "</style", _at, _end - _at, StringComparison.OrdinalIgnoreCase);
            close = close < 0 ? _end : close;
            new Scanner(_text, inside, _marks, _at, close).Read();
            _at = close;
        }
    }

    private void ReadAttributes()
    {
        var isValue = false;
        while (_at < _end)
        {
            var c = _text[_at];
            if (c == '>')
            {
                _at++;
                return;
            }

            if (c == '<')
            {
                return;
            }

            if (c is '"' or '\'')
            {
                Take(AfterAttribute(c), 's');
                isValue = false;
            }
            else if (c == '=')
            {
                _at++;
                isValue = true;
            }
            else if (IsRazor && c == '@' && Peek(_at + 1) is '(' or '*' or '@')
            {
                ReadRazor();
                isValue = false;
            }
            else if (char.IsWhiteSpace(c) || c is '/' or '?')
            {
                _at++;
            }
            else
            {
                var end = _at + 1;
                while (end < _end && !char.IsWhiteSpace(_text[end]) && _text[end] is not ('=' or '>' or '<' or '"' or '\'') && !(_text[end] == '/' && !isValue))
                {
                    end++;
                }

                Take(end, isValue ? 's' : 'f');
                isValue = false;
            }
        }
    }

    private int AfterAttribute(char quote)
    {
        var at = _at + 1;
        while (at < _end && _text[at] != quote)
        {
            at = IsRazor && Has("@(", at) ? AfterHole(("(", ')'), at + 1, canHaveLines: true, 0) : at + 1;
        }

        return Math.Min(_end, at + 1);
    }

    private void ReadEntity()
    {
        var at = _at + 1;
        while (at < _at + 12 && (char.IsAsciiLetterOrDigit(Peek(at)) || Peek(at) == '#'))
        {
            at++;
        }

        if (Peek(at) == ';' && at > _at + 1)
        {
            Take(at + 1, 'n');
        }
        else
        {
            _at++;
        }
    }

    private void ReadRazor()
    {
        if (Has("@*", _at))
        {
            Take(After("*@", _at + 2), 'c');
        }
        else if (Has("@(", _at))
        {
            _at = AfterHole(("(", ')'), _at + 1, canHaveLines: true, 0);
        }
        else if (IsLetter(Peek(_at + 1)) && !char.IsLetterOrDigit(Peek(_at - 1)))
        {
            Take(EndOfPlainWord(_at + 1), 'k');
        }
        else
        {
            _at += Peek(_at + 1) == '@' ? 2 : 1;
        }
    }

    // ---- Styles ----

    private enum StylePart
    {
        Start,
        Selector,
        Name,
        Value,
    }

    private void ReadStyle()
    {
        var part = StylePart.Start;
        while (_at < _end)
        {
            var c = _text[_at];
            if (char.IsWhiteSpace(c))
            {
                _at++;
            }
            else if (c is '{' or '}' or ';')
            {
                _at++;
                part = StylePart.Start;
            }
            else if (Has("/*", _at))
            {
                Take(After("*/", _at + 2), 'c');
            }
            else if (_language.LineComments.Length > 0 && Has("//", _at) && Peek(_at - 1) != ':')
            {
                Take(EndOfLine(_at), 'c');
            }
            else if (FindQuote(_at) is { } quote)
            {
                Take(AfterQuote(quote, _at, 0), 's');
            }
            else if (c == '@' && part == StylePart.Start && IsLetter(Peek(_at + 1)))
            {
                Take(EndOfStyleWord(_at + 1), 'k');
                part = StylePart.Value;
            }
            else
            {
                part = part == StylePart.Start ? (IsSelector() ? StylePart.Selector : StylePart.Name) : part;
                if (part == StylePart.Name && c == ':')
                {
                    _at++;
                    part = StylePart.Value;
                }
                else
                {
                    ReadStyleWord(c, part);
                }
            }
        }
    }

    private int EndOfStyleWord(int at)
    {
        while (at < _end && (IsLetter(_text[at]) || char.IsDigit(_text[at]) || _text[at] == '-'))
        {
            at++;
        }

        return at;
    }

    /// <summary>"a:hover {" and not "color:red;": what comes first decides.</summary>
    private bool IsSelector()
    {
        for (var at = _at; at < _at + (2 * MaxLook); at++)
        {
            if (Peek(at) is '{' or ';' or '}' or '\0')
            {
                return Peek(at) == '{';
            }
        }

        return true;
    }

    private void ReadStyleWord(char c, StylePart part)
    {
        var isWord = IsLetter(Peek(_at + 1)) || Peek(_at + 1) == '-';
        if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(Peek(_at + 1))))
        {
            var at = _at + 1;
            while (char.IsAsciiLetterOrDigit(Peek(at)) || Peek(at) == '%' || (Peek(at) == '.' && char.IsAsciiDigit(Peek(at + 1))))
            {
                at++;
            }

            Take(at, 'n');
        }
        else if (part == StylePart.Selector && c is '.' or '#' && isWord && part == StylePart.Selector)
        {
            Take(EndOfStyleWord(_at + 1), 't');
        }
        else if (part == StylePart.Selector && c == ':' && (isWord || Peek(_at + 1) == ':'))
        {
            Take(EndOfStyleWord(Peek(_at + 1) == ':' ? _at + 2 : _at + 1), 'k');
        }
        else if (part == StylePart.Value && c == '#' && char.IsAsciiHexDigit(Peek(_at + 1)))
        {
            Take(EndOfStyleWord(_at + 1), 'n');
        }
        else if (part == StylePart.Value && c == '!' && isWord)
        {
            Take(EndOfStyleWord(_at + 1), 'k');
        }
        else if (c is '$' or '@' && isWord)
        {
            Take(EndOfStyleWord(_at + 1), 't');
        }
        else if (IsLetter(c) || (c == '-' && isWord))
        {
            var end = EndOfStyleWord(_at);
            var kind = part switch
            {
                StylePart.Selector => 't',
                StylePart.Name => 'f',
                _ => Peek(end) == '(' ? 'f' : Has("--", _at) ? 't' : '\0',
            };
            if (kind == '\0')
            {
                _at = end;
            }
            else
            {
                Take(end, kind);
            }
        }
        else
        {
            _at++;
        }
    }
}
