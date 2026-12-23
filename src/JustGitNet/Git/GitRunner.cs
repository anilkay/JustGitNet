using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Options;

namespace JustGitNet.Git;

public sealed record GitResult(int ExitCode, string Output, string Error);

/// <summary>
/// Starts git without a shell and isolated from the machine's own git configuration, so that
/// neither a user's name nor the host's settings (hooks, aliases, filters) can change what runs.
/// </summary>
public sealed class GitRunner(IOptions<AppOptions> options, ILogger<GitRunner> logger)
{
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly string NullDevice = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";

    /// <summary>
    /// Starts a git process whose input and output the caller streams. Its error output is logged.
    /// The caller must dispose the process, and kill it when giving up early.
    /// </summary>
    public Process Start(IReadOnlyList<string> args, string? gitProtocol = null)
    {
        var process = Launch(args, gitProtocol);

        // Someone has to read stderr: git blocks as soon as an unread pipe is full.
        process.ErrorDataReceived += (_, line) =>
        {
            if (!string.IsNullOrWhiteSpace(line.Data))
            {
                logger.LogWarning("git {Command}: {Line}", CommandName(args), line.Data);
            }
        };
        process.BeginErrorReadLine();
        return process;
    }

    /// <summary>Runs git to completion and collects its output. Only for commands with small output.</summary>
    public async Task<GitResult> RunAsync(IReadOnlyList<string> args, CancellationToken ct = default)
    {
        using var process = Launch(args, gitProtocol: null);
        try
        {
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var error = process.StandardError.ReadToEndAsync(ct);
            await Task.WhenAll(output, error);
            await process.WaitForExitAsync(ct);
            return new GitResult(process.ExitCode, await output, await error);
        }
        catch
        {
            Kill(process);
            throw;
        }
    }

    public static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
            // It has already exited, which is all we wanted.
        }
    }

    private Process Launch(IReadOnlyList<string> args, string? gitProtocol)
    {
        var start = new ProcessStartInfo(options.Value.GitPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
        };

        // The data folder may belong to a different account than the one running the service.
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("safe.directory=*");
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name);
        }

        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = NullDevice;
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        if (gitProtocol is not null)
        {
            start.Environment["GIT_PROTOCOL"] = gitProtocol;
        }

        return Process.Start(start) ?? throw new InvalidOperationException("git could not be started.");
    }

    private static string CommandName(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == "-c")
            {
                i++;
            }
            else
            {
                return args[i];
            }
        }

        return "";
    }
}
