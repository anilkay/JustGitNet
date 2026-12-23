namespace JustGitNet.Git;

public sealed class PayloadTooLargeException() : IOException("The request body is larger than allowed.");

public sealed class ClientSilentException() : IOException("The client has stopped sending.");

/// <summary>
/// Reads another stream and fails as soon as it turns out to be longer than allowed, or when a single
/// read has to wait longer than allowed.
/// </summary>
public sealed class LimitedStream(Stream inner, long maxBytes, TimeSpan idleTimeout) : Stream
{
    public long BytesRead { get; private set; }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(idleTimeout);
        try
        {
            return Count(await inner.ReadAsync(buffer, patience.Token));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && patience.IsCancellationRequested)
        {
            throw new ClientSilentException();
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int Count(int read)
    {
        BytesRead += read;
        return BytesRead > maxBytes ? throw new PayloadTooLargeException() : read;
    }
}
