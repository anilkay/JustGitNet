namespace JustGitNet.Code;

/// <summary>
/// A coloured part of a text. The kinds are c comment, s text, k keyword, n number or value, t type, tag or variable, and
/// f function or name.
/// </summary>
internal readonly record struct Mark(int Start, int End, char Kind);

/// <summary>
/// Goes through a text once, from the beginning to the end. Wherever it looks ahead without moving on, it looks only a short
/// way, so the time it takes grows with the length of the text and not faster.
/// </summary>
internal sealed partial class Scanner
{
    private const int MaxLook = 200;
    private const int MaxDepth = 8;
    private const int MaxLostHereDocs = 50;

    private readonly string _text;
    private readonly Language _language;
    private readonly List<Mark> _marks;
    private readonly int _start;
    private readonly int _end;
    private int _at;

    // What came before: the last character that is not a space ('a' after a word or a value, 'k' after a keyword), and the last word.
    private char _previous;
    private string _word = "";
    private bool _isFirst = true;
    private string? _hereDoc;
    private int _lostHereDocs;
    private int _blockIndent = -1;

    private Scanner(string text, Language language, List<Mark> marks, int start, int end)
    {
        (_text, _language, _marks, _start, _end, _at) = (text, language, marks, start, end, start);
    }

    /// <summary>The coloured parts, in order and never overlapping.</summary>
    public static List<Mark> Read(string text, Language language)
    {
        var marks = new List<Mark>();
        new Scanner(text, language, marks, 0, text.Length).Read();
        return marks;
    }

    private void Read()
    {
        switch (_language.Grammar)
        {
            case Grammar.Markup: ReadMarkup(); break;
            case Grammar.Style: ReadStyle(); break;
            default: ReadCode(); break;
        }
    }

    // ---- Looking ----

    private char Peek(int at) => at >= _start && at < _end ? _text[at] : '\0';

    private bool Has(string part, int at) => at + part.Length <= _end && string.CompareOrdinal(_text, at, part, 0, part.Length) == 0;

    private int Find(string part, int from) => from >= _end ? -1 : _text.IndexOf(part, from, _end - from, StringComparison.Ordinal);

    private int EndOfLine(int at) => Find("\n", at) is var end and >= 0 ? end : _end;

    /// <summary>Where a part ends that goes on until the given text, or until the end of everything.</summary>
    private int After(string close, int from) => Find(close, from) is var at and >= 0 ? at + close.Length : _end;

    private static bool IsLetter(char c) => char.IsLetter(c) || c == '_';

    private bool IsInWord(char c) => char.IsLetterOrDigit(c) || c == '_' || (c != '\0' && _language.WordMarks.Contains(c));

    private bool IsAfterSpace(int at) => at == _start || Peek(at - 1) is ' ' or '\t' or '\n' or '(' or '[' or '{' or ',' or '=' or ';' or ':';

    /// <summary>Colours everything from here to the given place, and goes there.</summary>
    private void Take(int end, char kind)
    {
        if (end > _at)
        {
            _marks.Add(new Mark(_at, end, kind));
            _at = end;
        }

        _previous = 'a';
        _isFirst = false;
    }

    // ---- Code ----

    private void ReadCode()
    {
        while (_at < _end)
        {
            if ((_at == _start || _text[_at - 1] == '\n') && BeginLine())
            {
                continue;
            }

            var c = _text[_at];
            if (char.IsWhiteSpace(c))
            {
                _at++;
                if (c == '\n')
                {
                    _isFirst = true;
                    ReadHereDoc();
                }
            }
            else if (!(ReadComment() || ReadQuote(c) || ReadSpecial(c) || ReadNumber(c) || ReadWord(c)))
            {
                _previous = c;
                _isFirst = false;
                _at++;
            }
        }
    }

    private bool ReadComment()
    {
        foreach (var (open, close) in _language.BlockComments)
        {
            if (Has(open, _at) && (open[0] != '=' || _at == _start || _text[_at - 1] == '\n'))
            {
                TakeComment(_language.HasNestedComments ? AfterNested(open, close) : After(close, _at + open.Length));
                return true;
            }
        }

        foreach (var open in _language.LineComments)
        {
            // "$#" and "a#b" in a shell, and "#[Name]" in PHP.
            var isOther = open == "#" && ((!char.IsWhiteSpace(Peek(_at - 1)) && Peek(_at - 1) is not ('\0' or ';' or '(' or ')' or '{' or '}' or ',') && (_language.HasVariables || _language.NeedsSpace))
                || (Peek(_at + 1) == '[' && _language.Name == "PHP"));
            if (Has(open, _at) && !isOther && (!_language.NeedsSpace || IsAfterSpace(_at)))
            {
                TakeComment(EndOfLine(_at));
                return true;
            }
        }

        return false;
    }

    /// <summary>What a comment stands between is as if it were not there.</summary>
    private void TakeComment(int end)
    {
        var (previous, isFirst) = (_previous, _isFirst);
        Take(end, 'c');
        (_previous, _isFirst) = (previous, isFirst);
    }

    private int AfterNested(string open, string close)
    {
        var depth = 1;
        var at = _at + open.Length;
        while (at < _end && depth > 0)
        {
            if (Has(close, at))
            {
                depth--;
                at += close.Length;
            }
            else if (Has(open, at))
            {
                depth++;
                at += open.Length;
            }
            else
            {
                at++;
            }
        }

        return at;
    }

    private bool ReadQuote(char c)
    {
        if (FindQuote(_at) is not { } quote || (_language.NeedsSpace && !IsAfterSpace(_at)))
        {
            return false;
        }

        var end = AfterQuote(quote, _at, 0);
        var isKey = false;
        if (_language.HasKeyQuotes && c is '"' or '\'')
        {
            var colon = end;
            while (colon < end + 20 && Peek(colon) is ' ' or '\t')
            {
                colon++;
            }

            isKey = _language.HasKeyQuotes && Peek(colon) == ':';
        }

        Take(end, isKey ? 'f' : 's');
        return true;
    }

    private Quote? FindQuote(int at)
    {
        foreach (var quote in _language.Quotes)
        {
            if (Has(quote.Open, at) && (!quote.IsShort || IsCharacter(at)))
            {
                return quote;
            }
        }

        return null;
    }

    /// <summary>'x' or '\n' or '\u{1F600}', unlike the "'a" in "&amp;'a str".</summary>
    private bool IsCharacter(int at)
    {
        if (Peek(at + 1) == '\\')
        {
            for (var end = at + 3; end < at + 14; end++)
            {
                if (Peek(end) is '\'' or '\n' or '\0')
                {
                    return Peek(end) == '\'';
                }
            }

            return false;
        }

        return Peek(at + 1) is not ('\'' or '\n' or '\0') && (Peek(at + 2) == '\'' || (char.IsHighSurrogate(Peek(at + 1)) && Peek(at + 3) == '\''));
    }

    private int AfterQuote(Quote quote, int at, int depth)
    {
        var close = quote.Close;
        at += quote.Open.Length;
        if (quote.IsRaw)
        {
            var first = at;
            while (Peek(at) == '"')
            {
                at++;
            }

            close = new string('"', 3 + at - first);
        }

        while (at < _end)
        {
            var c = _text[at];
            if (quote.Hole is { } hole && depth < MaxDepth && Has(hole.Open, at))
            {
                // "{{" is a bracket and not a hole.
                at = hole.Open == "{" && Peek(at + 1) == '{' ? at + 2 : AfterHole(hole, at, quote.Lines, depth);
            }
            else if (c == quote.Escape && c != '\0' && at + 1 < _end)
            {
                at += 2;
            }
            else if (c == close[0] && Has(close, at))
            {
                at += close.Length;
                if (!quote.Doubled || !Has(close, at))
                {
                    return at;
                }

                at += close.Length;
            }
            else if (c == '\n' && !quote.Lines)
            {
                return at;
            }
            else
            {
                at++;
            }
        }

        return _end;
    }

    /// <summary>The end of the code inside a text. It may contain texts that contain code.</summary>
    private int AfterHole((string Open, char Close) hole, int at, bool canHaveLines, int depth)
    {
        at += hole.Open.Length;
        var open = 1;
        while (at < _end)
        {
            var c = _text[at];
            if (c == '\n' && !canHaveLines)
            {
                return at;
            }

            if (c == '\\' && at + 1 < _end && _text[at + 1] != '\n')
            {
                at += 2;
            }
            else if (c is '"' or '\'' or '`' or '$' or '@' && FindQuote(at) is { } quote)
            {
                at = AfterQuote(canHaveLines ? quote : quote with { Lines = false }, at, depth + 1);
            }
            else
            {
                at++;
                open += c == hole.Open[^1] ? 1 : c == hole.Close ? -1 : 0;
                if (open == 0)
                {
                    return at;
                }
            }
        }

        return _end;
    }

    /// <summary>What only some languages have.</summary>
    private bool ReadSpecial(char c)
    {
        switch (c)
        {
            case '$' when _language.HasVariables:
                return ReadVariable();
            case '@' when _language.AtWords != '\0':
                var name = Peek(_at + 1) == '@' ? _at + 2 : _at + 1;
                if (!IsLetter(Peek(name)))
                {
                    return false;
                }

                Take(EndOfPlainWord(name), _language.AtWords);
                return true;
            case '#' when _language.HasDirectives && _isFirst:
                return ReadDirective();
            case '/' when _language.HasRegex:
                return ReadRegex();
            case '<' when _language.HasTags:
                // "a < b" and "List<string>" are not tags.
                var tag = Peek(_at + 1) == '/' ? _at + 2 : _at + 1;
                if (!IsLetter(Peek(tag)) || (tag == _at + 1 && _previous is 'a' or ')' or ']'))
                {
                    return false;
                }

                _at = tag;
                Take(EndOfPlainWord(tag), 't');
                return true;
            case '<' when _language.HasHereDocs && Peek(_at + 1) == '<':
                BeginHereDoc();
                return true;
            default:
                return false;
        }
    }

    private int EndOfPlainWord(int at)
    {
        while (at < _end && (char.IsLetterOrDigit(_text[at]) || _text[at] == '_'))
        {
            at++;
        }

        return at;
    }

    private bool ReadVariable()
    {
        var next = Peek(_at + 1);
        if (next == '{')
        {
            for (var at = _at + 2; at < _at + MaxLook && Peek(at) is not ('\n' or '\0'); at++)
            {
                if (_text[at] == '}')
                {
                    Take(at + 1, 't');
                    return true;
                }
            }

            return false;
        }

        if (!IsLetter(next) && !char.IsDigit(next))
        {
            return false;
        }

        Take(EndOfPlainWord(_at + 1), 't');
        return true;
    }

    private bool ReadDirective()
    {
        var name = _at + 1;
        while (name < _at + 20 && Peek(name) is ' ' or '\t')
        {
            name++;
        }

        if (!IsLetter(Peek(name)))
        {
            return false;
        }

        var end = EndOfPlainWord(name);
        var isInclude = _text.AsSpan(name, end - name) is "include" or "import";
        Take(end, 'k');
        if (isInclude)
        {
            while (Peek(_at) == ' ')
            {
                _at++;
            }

            var line = EndOfLine(_at);
            if (Peek(_at) == '<' && _text.IndexOf('>', _at, line - _at) is var close and >= 0)
            {
                Take(close + 1, 's');
            }
        }

        return true;
    }

    /// <summary>A "/" begins a pattern where a value is expected; after a value it divides.</summary>
    private bool ReadRegex()
    {
        if (!"\0(,=:[!&|?{;+-*%~^k\n".Contains(_previous))
        {
            return false;
        }

        var isInSet = false;
        for (var at = _at + 1; at < _at + MaxLook && Peek(at) is not ('\n' or '\0'); at++)
        {
            var c = _text[at];
            if (c == '\\')
            {
                at++;
            }
            else if (c == '/' && !isInSet)
            {
                Take(Math.Min(_end, EndOfPlainWord(at + 1)), 's');
                return true;
            }
            else
            {
                isInSet = c == '[' || (isInSet && c != ']');
            }
        }

        return false;
    }

    // ---- Texts that end with a word of their own ----

    private void BeginHereDoc()
    {
        var at = _at + 2;
        _at += 2;
        _previous = '<';
        if (Peek(at) == '<')
        {
            _at++;
            return;
        }

        at += Peek(at) is '-' or '~' ? 1 : 0;
        at += Peek(at) is '"' or '\'' ? 1 : 0;
        if (IsLetter(Peek(at)) && EndOfPlainWord(at) is var end && end - at < MaxLook)
        {
            _hereDoc = _text[at..end];
        }
    }

    private void ReadHereDoc()
    {
        if (_hereDoc is not { } word)
        {
            return;
        }

        _hereDoc = null;
        for (var line = _at; line < _end && _lostHereDocs < MaxLostHereDocs;)
        {
            var end = EndOfLine(line);
            if (_text.AsSpan(line, end - line).Trim().SequenceEqual(word))
            {
                Take(end, 's');
                return;
            }

            line = end + 1;
        }

        _lostHereDocs++; // It was "1 << N".
    }

    // ---- Numbers and words ----

    private bool ReadNumber(char c)
    {
        if (!_language.HasNumbers || !(char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(Peek(_at + 1)) && _previous != '.')))
        {
            return false;
        }

        var isHex = c == '0' && Peek(_at + 1) is 'x' or 'X';
        var at = _at + 1;
        while (at < _end)
        {
            var next = _text[at];
            if (next is '+' or '-' && Peek(at - 1) is 'e' or 'E' && !isHex && char.IsAsciiDigit(Peek(at + 1)))
            {
                at++;
            }
            else if (char.IsAsciiLetterOrDigit(next) || (next == '.' && char.IsAsciiDigit(Peek(at + 1))) || (_language.DigitMarks.Contains(next) && char.IsAsciiLetterOrDigit(Peek(at + 1))))
            {
                at++;
            }
            else
            {
                break;
            }
        }

        Take(at, 'n');
        return true;
    }

    private bool ReadWord(char c)
    {
        if (!IsLetter(c) && !(c == '$' && _language.WordMarks.Contains('$')))
        {
            return false;
        }

        var end = _at + 1;
        while (end < _end && IsInWord(_text[end]))
        {
            end++;
        }

        // The "?" of Ruby's "defined?" and the "-" at the end of "a-" are not worth more than this.
        var word = _text[_at..end];
        var isMember = _previous == '.' && Peek(_at - 1) == '.' && Peek(_at - 2) != '.';
        char? kind = null;
        if (!isMember && _language.Keywords.Contains(word) && (_isFirst || !_language.HasKeywordsFirst))
        {
            kind = 'k';
        }
        else if (!isMember && _language.Constants.Contains(word))
        {
            kind = 'n';
        }
        else if (_language.HasFunctions && Peek(end) == '(')
        {
            kind = _language.HasTypes && char.IsUpper(c) && _word == "new" ? 't' : 'f';
        }
        else if (_language.HasTypes && char.IsUpper(c))
        {
            kind = 't';
        }

        if (kind is { } known)
        {
            Take(end, known);
        }

        _at = end;
        _word = word;
        _previous = kind == 'k' ? 'k' : 'a';
        _isFirst = false;
        return true;
    }
}
