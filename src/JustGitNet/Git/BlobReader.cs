using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace JustGitNet.Git;

/// <summary>Reads files of a repository one after the other as they are, through a single git and without holding one in memory.</summary>
public sealed class BlobReader(Process process) : IDisposable
{
    private readonly BufferedStream _output = new(process.StandardOutput.BaseStream, 64 * 1024);
    private Content? _open;

    /// <summary>Only the objects in the folder are found; with none, those of the repository.</summary>
    public static BlobReader Start(GitRunner git, string repoPath, IReadOnlyDictionary<string, string> environment) =>
        new(git.Start(["--git-dir", repoPath, "cat-file", "--batch"], environment: environment));

    /// <summary>Each byte becomes one character. Null if there is no such file.</summary>
    public async Task<TextReader?> OpenAsync(string id, CancellationToken ct)
    {
        if (_open is not null)
        {
            await _open.SkipAsync(ct);
            _open = null;
        }

        await process.StandardInput.WriteAsync($"{id}\n".AsMemory(), ct);
        await process.StandardInput.FlushAsync(ct);

        // "<id> blob <size>", or "<id> missing".
        var header = new StringBuilder();
        var one = new byte[1];
        while (true)
        {
            await _output.ReadExactlyAsync(one, ct);
            if (one[0] == '\n')
            {
                break;
            }

            header.Append((char)one[0]);
        }

        if (header.ToString().Split(' ') is not [_, var type, var size])
        {
            return null;
        }

        _open = new Content(_output, long.Parse(size, CultureInfo.InvariantCulture));
        return type == "blob" ? _open : null;
    }

    public void Dispose()
    {
        GitRunner.Kill(process);
        process.Dispose();
    }

    private sealed class Content(Stream from, long length) : TextReader
    {
        private readonly byte[] _buffer = new byte[64 * 1024];

        // git puts a line break behind it.
        private long _left = length + 1;

        public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken ct = default)
        {
            var wanted = (int)Math.Min(Math.Min(buffer.Length, _buffer.Length), _left - 1);
            if (wanted <= 0)
            {
                return 0;
            }

            var read = await from.ReadAsync(_buffer.AsMemory(0, wanted), ct);
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            _left -= read;
            return Encoding.Latin1.GetChars(_buffer.AsSpan(0, read), buffer.Span);
        }

        public async Task SkipAsync(CancellationToken ct)
        {
            while (_left > 0)
            {
                var read = await from.ReadAsync(_buffer.AsMemory(0, (int)Math.Min(_buffer.Length, _left)), ct);
                _left = read > 0 ? _left - read : throw new EndOfStreamException();
            }
        }
    }
}
