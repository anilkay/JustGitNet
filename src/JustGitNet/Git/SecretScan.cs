using System.Buffers;
using System.Globalization;
using System.Text.RegularExpressions;

namespace JustGitNet.Git;

public sealed record SecretFinding(string Commit, string Path, int Line, string Kind);

/// <summary>Reads changes as "git log -p -U0 --cc" prints them, and looks for secrets in the lines they add.</summary>
public sealed partial class SecretScan
{
    public const string PrivateKey = "Özel anahtar";

    /// <summary>Nobody reads more than this in a terminal, and one is reason enough to refuse.</summary>
    public const int MaxFindings = 20;

    private const int BufferSize = 64 * 1024;

    private readonly List<SecretFinding> _findings = [];
    private string _commit = "";
    private string _path = "";
    private bool _isInHunk;
    private bool _isAdded;
    private int _parents = 1;
    private int _line;

    // The line where a private key begins, as long as nothing but its header has followed. Zero if there is none.
    private int _keyStart;

    public IReadOnlyList<SecretFinding> Findings => _findings;

    public bool IsFull => _findings.Count >= MaxFindings;

    /// <summary>Reads to the end, or until it has found enough. A line is never collected as a whole, however long it is.</summary>
    public async Task ReadAsync(TextReader reader, CancellationToken ct = default)
    {
        var buffer = ArrayPool<char>.Shared.Rent(BufferSize);
        try
        {
            var length = 0;
            var isContinued = false;
            while (!IsFull)
            {
                var read = await reader.ReadAsync(buffer.AsMemory(length, BufferSize - length), ct);
                if (read == 0)
                {
                    if (length > 0)
                    {
                        Read(buffer.AsSpan(0, length), isContinued);
                    }

                    return;
                }

                length += read;
                var start = 0;
                while (buffer.AsSpan(start, length - start).IndexOf('\n') is >= 0 and var end)
                {
                    Read(buffer.AsSpan(start, end), isContinued);
                    isContinued = false;
                    start += end + 1;
                }

                if (start == 0 && length == BufferSize)
                {
                    // Something at the cut could be a half; the next piece begins a little earlier and has it whole.
                    Read(buffer.AsSpan(0, length), isContinued);
                    isContinued = true;
                    start = length - SecretPatterns.MaxLength;
                }

                length -= start;
                buffer.AsSpan(start, length).CopyTo(buffer);
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    private void Read(ReadOnlySpan<char> text, bool isContinued)
    {
        if (isContinued)
        {
            if (_isInHunk && _isAdded)
            {
                Check(text);
            }

            return;
        }

        // Every line of a file has a sign in front of it here, so none can be taken for one of these.
        if (text.StartsWith("commit "))
        {
            (_commit, _isInHunk) = (text["commit ".Length..].ToString(), false);
        }
        else if (text.StartsWith("diff "))
        {
            _isInHunk = false;
        }
        else if (text.StartsWith("@@"))
        {
            var numbers = HunkPattern().Match(text.ToString());
            _isInHunk = numbers.Success;
            _parents = text.IndexOfAnyExcept('@') - 1;
            _line = numbers.Success && int.TryParse(numbers.Groups[1].ValueSpan, CultureInfo.InvariantCulture, out var first) ? first - 1 : 0;
            _keyStart = 0;
        }
        else if (_isInHunk)
        {
            ReadContent(text);
        }
        else if (text.StartsWith("+++ "))
        {
            // git ends a name with spaces in it with a tab.
            var path = text["+++ ".Length..].TrimEnd('\t');
            _path = (path.StartsWith("b/") ? path[2..] : path).ToString();
        }
    }

    private void ReadContent(ReadOnlySpan<char> text)
    {
        _isAdded = false;
        if (text.Length < _parents || text[0] == '\\')
        {
            return;
        }

        var signs = text[.._parents];
        if (signs.Contains('-'))
        {
            return;
        }

        _line++;
        if (signs.Contains('+'))
        {
            _isAdded = true;
            Check(text[_parents..]);
        }
    }

    private void Check(ReadOnlySpan<char> text)
    {
        foreach (var kind in SecretPatterns.Find(text))
        {
            Add(_line, kind);
        }

        CheckKey(text);
    }

    /// <summary>The first line of a key alone is in many programs that read keys. With the beginning of a content it is a key.</summary>
    private void CheckKey(ReadOnlySpan<char> text)
    {
        if (_keyStart > 0 && _keyStart < _line)
        {
            if (KeyContentPattern().IsMatch(text))
            {
                Add(_keyStart, PrivateKey);
                _keyStart = 0;
            }
            else if (!KeyHeaderPattern().IsMatch(text))
            {
                _keyStart = 0;
            }
        }

        if (text.Contains("PRIVATE KEY", StringComparison.Ordinal))
        {
            if (KeyInOneLinePattern().IsMatch(text))
            {
                Add(_line, PrivateKey);
            }
            else if (KeyStartPattern().IsMatch(text))
            {
                _keyStart = _line;
            }
        }
    }

    private void Add(int line, string kind)
    {
        var finding = new SecretFinding(_commit, _path, line, kind);
        if (!IsFull && !_findings.Contains(finding))
        {
            _findings.Add(finding);
        }
    }

    [GeneratedRegex(@"^@@+ .*?\+([0-9]+)(?:,[0-9]+)? @@")]
    private static partial Regex HunkPattern();

    [GeneratedRegex("-----BEGIN (?:[A-Z]+ )?PRIVATE KEY(?: BLOCK)?-----[\\s\"',\\\\+]*$")]
    private static partial Regex KeyStartPattern();

    [GeneratedRegex("-----BEGIN (?:[A-Z]+ )?PRIVATE KEY(?: BLOCK)?-----(?:\\\\r|\\\\n|\\s)+[A-Za-z0-9+/]{40}")]
    private static partial Regex KeyInOneLinePattern();

    [GeneratedRegex("^[\\s\"'+*#/]*[A-Za-z0-9+/]{40}")]
    private static partial Regex KeyContentPattern();

    // "Proc-Type: 4,ENCRYPTED", "Version: ..." and the empty line after them.
    [GeneratedRegex(@"^\s*(?:[A-Z][A-Za-z-]*: .*)?$")]
    private static partial Regex KeyHeaderPattern();
}
