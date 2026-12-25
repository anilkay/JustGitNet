using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Options;

namespace JustGitNet.Git;

/// <summary>IsCut tells that git had more to print than was asked for; it was stopped, so ExitCode means nothing.</summary>
public sealed record GitResult(int ExitCode, string Output, string Error, bool IsCut = false);

/// <summary>
/// Starts git without a shell and isolated from the machine's own git configuration, so that
/// neither a user's name nor the host's settings (hooks, aliases, filters) can change what runs.
/// </summary>
public sealed class GitRunner(IOptions<AppOptions> options, ILogger<GitRunner> logger)
{
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    // Far more than any command here should print. What is printed can come from anyone who may push.
    private const int MaxOutput = 16 * 1024 * 1024;

    private static readonly string NullDevice = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";

    /// <summary>
    /// Starts a git process whose input and output the caller streams. Its error output is logged.
    /// The caller must dispose the process, and kill it when giving up early.
    /// </summary>
    public Process Start(IReadOnlyList<string> args, string? gitProtocol = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        var process = Launch(args, gitProtocol, environment: environment);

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

    /// <summary>
    /// Runs git to completion and collects its output. Only for commands with small output: too much of it
    /// is an error, unless cutAt says how much of it is enough. A field, which ends at a NUL or a line break,
    /// keeps its first maxField characters. With an objectFolder, git writes new objects there and not into the
    /// repository. The input is what git reads from its standard input.
    /// </summary>
    public async Task<GitResult> RunAsync(
        IReadOnlyList<string> args, CancellationToken ct = default, int maxField = int.MaxValue, int? cutAt = null,
        string? objectFolder = null, string? input = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        using var process = Launch(args, gitProtocol: null, objectFolder, environment);
        try
        {
            // Written while the output is read: git answers before it has read everything.
            var writing = WriteAsync(process.StandardInput, input, ct);
            var output = CollectAsync(process.StandardOutput, maxField, cutAt, ct);
            var error = CollectAsync(process.StandardError, int.MaxValue, cutAt: null, ct);

            // When one of them gives up, git waits for ever to write the rest, so the other would never end.
            await await Task.WhenAny(output, error);
            var (text, isCut) = await output;
            if (isCut)
            {
                Kill(process);
            }

            var (errorText, _) = await error;
            await writing;
            await process.WaitForExitAsync(ct);
            return new GitResult(process.ExitCode, text, errorText, isCut);
        }
        catch
        {
            Kill(process);
            throw;
        }
    }

    private static async Task WriteAsync(StreamWriter to, string? input, CancellationToken ct)
    {
        try
        {
            await to.WriteAsync(input.AsMemory(), ct);
            to.Close();
        }
        catch (IOException)
        {
            // git has stopped reading; its exit code says why.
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

    private static async Task<(string Text, bool IsCut)> CollectAsync(StreamReader reader, int maxField, int? cutAt, CancellationToken ct)
    {
        var text = new StringBuilder();
        var buffer = new char[8 * 1024];
        var fieldLength = 0;
        int read;
        while ((read = await reader.ReadAsync(buffer, ct)) > 0)
        {
            foreach (var character in buffer.AsSpan(0, read))
            {
                if (character is '\0' or '\n')
                {
                    fieldLength = 0;
                    text.Append(character);
                }
                else if (fieldLength < maxField)
                {
                    fieldLength++;
                    text.Append(character);
                }
            }

            if (text.Length > cutAt)
            {
                return (text.ToString(), IsCut: true);
            }

            if (text.Length > MaxOutput)
            {
                throw new InvalidOperationException("git printed more than expected.");
            }
        }

        return (text.ToString(), IsCut: false);
    }

    private Process Launch(
        IReadOnlyList<string> args, string? gitProtocol, string? objectFolder = null, IReadOnlyDictionary<string, string>? environment = null)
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

        // So that a search which ignores case knows that "ü" and "Ü" are the same letter.
        start.Environment["LC_ALL"] = "C.UTF-8";

        // Replace refs let anyone who may push pretend that a commit has other parents, which would get
        // past the force check and show a history on the pages that nobody can clone.
        start.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        if (gitProtocol is not null)
        {
            start.Environment["GIT_PROTOCOL"] = gitProtocol;
        }

        if (objectFolder is not null)
        {
            start.Environment["GIT_OBJECT_DIRECTORY"] = objectFolder;
        }

        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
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
