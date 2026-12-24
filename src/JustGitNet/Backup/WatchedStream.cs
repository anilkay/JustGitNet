namespace JustGitNet.Backup;

/// <summary>Passes on what is read from another stream, which stays open, and remembers how much it was and how it ended.</summary>
internal sealed class WatchedStream(Stream inner) : Stream
{
    public long Count { get; private set; }

    /// <summary>The last four bytes read so far as a number, the first of them being the lowest.</summary>
    public uint LastFour { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => Count; set => throw new NotSupportedException(); }

    public override int Read(Span<byte> buffer) => Watch(buffer[..inner.Read(buffer)]);

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Watch(buffer[..await inner.ReadAsync(buffer, cancellationToken)].Span);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush() { }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int Watch(ReadOnlySpan<byte> read)
    {
        Count += read.Length;
        foreach (var value in read[Math.Max(0, read.Length - 4)..])
        {
            LastFour = (LastFour >> 8) | ((uint)value << 24);
        }

        return read.Length;
    }
}
