using System.Globalization;
using System.Text;

namespace JustGitNet.Git;

/// <summary>One line of a push: move a ref from one commit to another. An id of zeros means "no commit".</summary>
public sealed record RefCommand(string OldId, string NewId, string RefName)
{
    public bool IsCreate => OldId.All(digit => digit == '0') && !IsDelete;

    public bool IsDelete => NewId.All(digit => digit == '0');
}

/// <summary>
/// The list at the start of a push request. It decides who may push what, so anything git might read
/// differently from this class is refused instead of guessed at.
/// </summary>
public sealed record PushCommands(IReadOnlyList<RefCommand> Commands, IReadOnlyList<string> Options, bool SideBand, bool Atomic, byte[] Raw)
{
    private const int MaxListBytes = 8 * 1024 * 1024;
    private const int MaxRefNameLength = 1024;
    private const int LengthDigits = 4;
    private const int IdLength = 40;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Reads up to and including the flush packet that ends the list, or the list of options ("git push -o") if there is
    /// one, and not a byte further: the pack follows. Raw holds exactly what was read.
    /// </summary>
    public static async Task<PushCommands> ReadAsync(Stream body, CancellationToken ct)
    {
        var raw = new MemoryStream();
        var commands = new List<RefCommand>();
        var options = new List<string>();
        var sideBand = false;
        var atomic = false;
        var hasOptions = false;
        try
        {
            while (await ReadPacketAsync(body, raw, ct) is { } line)
            {
                if (line.StartsWith("shallow ", StringComparison.Ordinal))
                {
                    continue;
                }

                var end = line.IndexOf('\0');
                commands.Add(ParseCommand(end < 0 ? line : line[..end]));
                if (end >= 0)
                {
                    var capabilities = line[(end + 1)..].Split(' ', '\n');
                    sideBand |= capabilities.Contains("side-band-64k");
                    atomic |= capabilities.Contains("atomic");
                    hasOptions |= capabilities.Contains("push-options");
                }
            }

            while (hasOptions && await ReadPacketAsync(body, raw, ct) is { } option)
            {
                options.Add(option);
            }
        }
        catch (Exception error) when (error is EndOfStreamException or DecoderFallbackException)
        {
            throw new InvalidDataException("The command list is damaged.", error);
        }

        return new PushCommands(commands, options, sideBand, atomic, raw.ToArray());
    }

    /// <summary>Returns the packet's text, or null for a flush packet.</summary>
    private static async Task<string?> ReadPacketAsync(Stream body, MemoryStream raw, CancellationToken ct)
    {
        var digits = new byte[LengthDigits];
        await body.ReadExactlyAsync(digits, ct);
        raw.Write(digits);
        if (!int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var length)
            || length is > 0 and <= LengthDigits)
        {
            throw new InvalidDataException("A packet has an invalid length.");
        }

        if (length == 0)
        {
            return null;
        }

        if (raw.Length + length > MaxListBytes)
        {
            throw new InvalidDataException("The command list is too long.");
        }

        var payload = new byte[length - LengthDigits];
        await body.ReadExactlyAsync(payload, ct);
        raw.Write(payload);

        // git ignores a single line break at the end of a packet.
        return StrictUtf8.GetString(payload.AsSpan(0, payload[^1] == '\n' ? payload.Length - 1 : payload.Length));
    }

    private static RefCommand ParseCommand(string text)
    {
        const int refStart = (IdLength + 1) * 2;
        if (text.Length <= refStart || text[IdLength] != ' ' || text[refStart - 1] != ' ')
        {
            throw new InvalidDataException("Expected an old id, a new id and a ref name.");
        }

        var command = new RefCommand(text[..IdLength], text[(IdLength + 1)..(refStart - 1)], text[refStart..]);
        return command.OldId.All(char.IsAsciiHexDigit)
            && command.NewId.All(char.IsAsciiHexDigit)
            && command.RefName.Length <= MaxRefNameLength
            && !command.RefName.Any(char.IsControl)
                ? command
                : throw new InvalidDataException("An id or a ref name is not valid.");
    }
}
