using System.Diagnostics;

namespace JustGitNet.Git;

/// <summary>Connects one HTTP request to one git process, streaming in both directions at once.</summary>
public sealed class GitExchange(Process process, HttpContext context)
{
    private const int BufferSize = 64 * 1024;
    private static readonly TimeSpan CleanupTime = TimeSpan.FromSeconds(5);

    private volatile bool _forward = true;

    /// <summary>
    /// True for a push. A push whose body arrived completely is finished even if the client is gone, and
    /// one that was cut off gets a moment to remove what it received. Killing git instead could leave a
    /// lock file behind, which would block the branch for good.
    /// </summary>
    public bool IsPush { get; init; }

    /// <summary>Hears everything git answers, even when the client no longer does.</summary>
    public PushReport? Report { get; init; }

    /// <summary>Sent before git's own output, once there is any.</summary>
    public ReadOnlyMemory<byte> Prefix { get; init; }

    /// <summary>Part of the request that was already read. git gets it before the rest.</summary>
    public ReadOnlyMemory<byte> Head { get; init; }

    /// <summary>Returns git's exit code. When it throws, the process has ended.</summary>
    public async Task<int> RunAsync(Stream input)
    {
        using var stopSending = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        await using var killOnAbort = IsPush ? default : context.RequestAborted.Register(() => GitRunner.Kill(process));

        // One after the other would deadlock as soon as git waits for us to read what it writes.
        var sending = SendAsync(input, stopSending.Token);
        var receiving = ReceiveAsync();
        try
        {
            if (await Task.WhenAny(sending, receiving) == sending)
            {
                await sending;
            }

            await receiving;

            // git may finish without reading everything, for example when it refuses a request.
            await stopSending.CancelAsync();
            await sending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch
        {
            _forward = false;
            if (IsPush)
            {
                await LetGitCleanUpAsync();
            }

            GitRunner.Kill(process);
            await stopSending.CancelAsync();
            await Task.WhenAll(sending, receiving).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw;
        }
    }

    private async Task SendAsync(Stream input, CancellationToken ct)
    {
        var buffer = new byte[BufferSize];
        var next = Head;
        do
        {
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(next, CancellationToken.None);
            }
            catch (IOException)
            {
                return; // git has stopped reading; its output says why.
            }

            next = buffer.AsMemory(0, await input.ReadAsync(buffer, ct));
        }
        while (next.Length > 0);

        CloseInput();
    }

    private async Task ReceiveAsync()
    {
        var response = context.Response.Body;
        var output = process.StandardOutput.BaseStream;
        var buffer = new byte[BufferSize];
        var isFirst = true;
        int read;
        while ((read = await output.ReadAsync(buffer)) > 0)
        {
            Report?.Listen(buffer.AsSpan(0, read));
            if (!_forward)
            {
                continue;
            }

            try
            {
                if (isFirst)
                {
                    isFirst = false;
                    await response.WriteAsync(Prefix, context.RequestAborted);
                }

                // Flushed at once: git's keepalives must reach proxies that give up on silent connections.
                await response.WriteAsync(buffer.AsMemory(0, read), context.RequestAborted);
                await response.FlushAsync(context.RequestAborted);
            }
            catch (Exception) when (IsPush)
            {
                _forward = false;
            }
        }
    }

    private async Task LetGitCleanUpAsync()
    {
        CloseInput();
        using var timeout = new CancellationTokenSource(CleanupTime);
        await process.WaitForExitAsync(timeout.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private void CloseInput()
    {
        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // git closed its end first.
        }
    }
}
