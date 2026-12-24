using System.Globalization;
using System.Text;

namespace JustGitNet.Git;

/// <summary>
/// Listens to what git answers to a push. Only this says which refs really moved: git refuses some on its own, and by the time
/// anyone looks, another push may have moved them again.
/// </summary>
public sealed class PushReport(bool sideBand)
{
    // One line for each ref, and the list of refs in a push is limited to less.
    private const int MaxBytes = 32 * 1024 * 1024;
    private const int LengthDigits = 4;
    private const byte DataChannel = 1;

    private readonly MemoryStream _heard = new();

    public void Listen(ReadOnlySpan<byte> data)
    {
        if (_heard.Length + data.Length <= MaxBytes)
        {
            _heard.Write(data);
        }
    }

    /// <summary>The refs git has changed, or null if it was not asked for a report or could not finish it.</summary>
    public IReadOnlySet<string>? ReadLanded()
    {
        var data = _heard.GetBuffer().AsMemory(0, (int)_heard.Length);
        if (sideBand)
        {
            var inner = new MemoryStream();
            foreach (var packet in ReadPackets(data).Packets)
            {
                if (packet.Length > 0 && packet.Span[0] == DataChannel)
                {
                    inner.Write(packet.Span[1..]);
                }
            }

            data = inner.GetBuffer().AsMemory(0, (int)inner.Length);
        }

        var (packets, isComplete) = ReadPackets(data);
        var lines = packets.ConvertAll(packet => Encoding.UTF8.GetString(packet.Span).TrimEnd('\n'));
        return isComplete && lines is [var first, ..] && first.StartsWith("unpack ", StringComparison.Ordinal)
            ? lines.Where(line => line.StartsWith("ok ", StringComparison.Ordinal)).Select(line => line[3..]).ToHashSet(StringComparer.Ordinal)
            : null;
    }

    /// <summary>The packets up to the flush packet that ends them. Without it, something is missing.</summary>
    private static (List<ReadOnlyMemory<byte>> Packets, bool IsComplete) ReadPackets(ReadOnlyMemory<byte> data)
    {
        var packets = new List<ReadOnlyMemory<byte>>();
        while (data.Length >= LengthDigits
            && int.TryParse(data.Span[..LengthDigits], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var length))
        {
            if (length == 0)
            {
                return (packets, IsComplete: true);
            }

            if (length < LengthDigits || length > data.Length)
            {
                break;
            }

            packets.Add(data[LengthDigits..length]);
            data = data[length..];
        }

        return (packets, IsComplete: false);
    }
}
