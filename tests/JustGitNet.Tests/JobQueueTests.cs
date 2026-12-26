using JustGitNet.Outside;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustGitNet.Tests;

public sealed class JobQueueTests : IDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection().BuildServiceProvider();
    private readonly JobQueue _jobs;

    public JobQueueTests() => _jobs = new JobQueue(_services.GetRequiredService<IServiceScopeFactory>(), NullLogger<JobQueue>.Instance);

    public void Dispose()
    {
        _jobs.Dispose();
        _services.Dispose();
    }

    [Theory]
    [InlineData("import", "webhook:1")]
    [InlineData("import", "mirror:1")]
    [InlineData("mirror", "push:1")]
    public async Task Slow_work_of_one_kind_does_not_hold_up_another(string slow, string other)
    {
        for (var i = 0; i < 20; i++)
        {
            _jobs.Add($"{slow}:{i}", async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return null;
            });
        }

        var done = new TaskCompletionSource();
        _jobs.Add(other, (_, _) =>
        {
            done.SetResult();
            return Task.FromResult<TimeSpan?>(null);
        });
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Only_some_of_a_kind_run_at_once()
    {
        var (running, most) = (0, 0);
        var all = Enumerable.Range(0, 20).Select(_ => new TaskCompletionSource()).ToList();
        for (var i = 0; i < all.Count; i++)
        {
            var done = all[i];
            _jobs.Add($"import:{i}", async (_, ct) =>
            {
                lock (all)
                {
                    most = Math.Max(most, ++running);
                }

                await Task.Delay(20, ct);
                lock (all)
                {
                    running--;
                }

                done.SetResult();
                return null;
            });
        }

        await Task.WhenAll(all.Select(done => done.Task)).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.InRange(most, 1, 4);
    }
}
