using System.Collections.Concurrent;

namespace JustGitNet.Outside;

/// <summary>
/// Work that no request waits for. Jobs with the same key run one after the other in the order they came, others side by side.
/// A key is a kind and mostly a number: "import:3". Each kind has room of its own, so that slow servers which some jobs talk to hold up no others.
/// Nothing is stored: what must survive a restart has to be written down by the job's owner.
/// </summary>
public sealed class JobQueue(IServiceScopeFactory scopes, ILogger<JobQueue> logger) : IHostedService, IDisposable
{
    /// <summary>Returns null when it is done, or how long to wait before it runs again. Others with its key wait as well.</summary>
    public delegate Task<TimeSpan?> Job(IServiceProvider services, CancellationToken ct);

    // Of each kind.
    private const int MaxAtOnce = 4;
    private const int MaxWaiting = 200;

    private readonly Dictionary<string, Queue<Job>> _waiting = [];
    private readonly HashSet<Task> _running = [];
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _rooms = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();

    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>Never throws, so that it can be called when something else has just been finished. False if the job was left out.</summary>
    public bool Add(string key, Job job)
    {
        lock (_lock)
        {
            if (_stop.IsCancellationRequested)
            {
                return false;
            }

            if (_waiting.TryGetValue(key, out var queue))
            {
                if (queue.Count >= MaxWaiting)
                {
                    logger.LogWarning("Too much is waiting for {Key}; something was left out", key);
                    return false;
                }

                queue.Enqueue(job);
                return true;
            }

            _waiting[key] = new Queue<Job>([job]);
            Track(Task.Run(() => WorkAsync(key)));
            return true;
        }
    }

    /// <summary>Adds the job when the time has passed. Until then the others with this key go on.</summary>
    public void AddLater(string key, TimeSpan delay, Job job)
    {
        lock (_lock)
        {
            if (!_stop.IsCancellationRequested)
            {
                Track(WaitAsync());
            }
        }

        async Task WaitAsync()
        {
            await Task.Delay(delay, _stop.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
            Add(key, job);
        }
    }

    public async Task StopAsync(CancellationToken ct)
    {
        Task[] running;
        lock (_lock)
        {
            _stop.Cancel();
            running = [.. _running];
        }

        await Task.WhenAll(running).WaitAsync(ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    public void Dispose()
    {
        // Not the sources of the tokens: a job that did not end in time may still look at them.
        _stop.Cancel();
    }

    private void Track(Task task)
    {
        _running.Add(task);
        _ = task.ContinueWith(
            done =>
            {
                lock (_lock)
                {
                    _running.Remove(done);
                }
            },
            CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private async Task WorkAsync(string key)
    {
        var room = _rooms.GetOrAdd(key.Split(':')[0], _ => new SemaphoreSlim(MaxAtOnce));
        while (true)
        {
            Job job;
            lock (_lock)
            {
                if (_stop.IsCancellationRequested || !_waiting[key].TryDequeue(out job!))
                {
                    _waiting.Remove(key);
                    return;
                }
            }

            try
            {
                while (await RunAsync(job, room) is { } pause)
                {
                    await Task.Delay(pause, _stop.Token);
                }
            }
            catch (Exception error)
            {
                if (!_stop.IsCancellationRequested)
                {
                    logger.LogError(error, "Work for {Key} failed", key);
                }
            }
        }
    }

    private async Task<TimeSpan?> RunAsync(Job job, SemaphoreSlim room)
    {
        await room.WaitAsync(_stop.Token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await job(scope.ServiceProvider, _stop.Token);
        }
        finally
        {
            room.Release();
        }
    }
}
