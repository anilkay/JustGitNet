using System.Net;
using System.Net.Http.Headers;
using System.Text;
using JustGitNet.Accounts;
using JustGitNet.Git;
using JustGitNet.Mcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace JustGitNet.Tests;

/// <summary>What one user, or somebody without a token, may take of the server at a time.</summary>
public sealed class LimiterTests(AppFixture app) : IClassFixture<AppFixture>
{
    [Fact]
    public async Task One_user_runs_only_so_many_git_requests_at_once()
    {
        var user = await app.AddUserAsync("cokgit");
        var other = await app.AddUserAsync("azgit");
        foreach (var owner in new[] { user, other })
        {
            await app.AddRepoAsync(owner, "proje");
        }

        using var http = new HttpClient { BaseAddress = app.BaseAddress };
        async Task<HttpStatusCode> AskAsync(string name)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/{name}/proje.git/info/refs?service=git-upload-pack");
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{name}:{app.TokenOf(name)}")));
            return (await http.SendAsync(request)).StatusCode;
        }

        var limiter = app.Services.GetRequiredService<GitLimiter>();
        var running = new List<IDisposable>();
        for (var i = 0; i < GitLimiter.AtOnce; i++)
        {
            var lease = await limiter.EnterAsync(user.Id, default);
            Assert.True(lease.IsAcquired);
            running.Add(lease);
        }

        // Some wait for their turn; more than that are sent away.
        using var stop = new CancellationTokenSource();
        var waiting = Enumerable.Range(0, GitLimiter.Waiting).Select(_ => limiter.EnterAsync(user.Id, stop.Token).AsTask()).ToList();
        Assert.Equal(HttpStatusCode.TooManyRequests, await AskAsync("cokgit"));
        Assert.Equal(HttpStatusCode.OK, await AskAsync("azgit"));

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(waiting));
        running.ForEach(lease => lease.Dispose());
        Assert.Equal(HttpStatusCode.OK, await AskAsync("cokgit"));
    }

    [Fact]
    public async Task All_users_together_run_only_so_many_git_requests()
    {
        await using var limiter = new GitLimiter();
        var running = new List<IDisposable>();
        for (var i = 0; i < GitLimiter.AtOnceTogether; i++)
        {
            var lease = await limiter.EnterAsync(i / GitLimiter.AtOnce, default);
            Assert.True(lease.IsAcquired);
            running.Add(lease);
        }

        // Somebody else has to wait, and gets the first place that becomes free.
        var next = limiter.EnterAsync(1000, default).AsTask();
        await Task.Delay(50);
        Assert.False(next.IsCompleted);
        running[0].Dispose();
        using var late = await next.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(late.IsAcquired);
        running.ForEach(lease => lease.Dispose());
    }

    [Fact]
    public async Task An_agent_does_not_use_up_the_room_of_the_build_server()
    {
        var user = await app.AddUserAsync("ikiside");
        var agents = app.Services.GetRequiredService<McpLimiter>();
        using var http = new HttpClient { BaseAddress = app.BaseAddress };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", app.TokenOf("ikiside"));

        // Every ten seconds there is room for some more, which may be just between the last call and the request.
        var answer = HttpStatusCode.OK;
        for (var round = 0; round < 3 && answer != HttpStatusCode.TooManyRequests; round++)
        {
            for (var i = 0; i < 2 * McpLimiter.PerMinute; i++)
            {
                (await agents.EnterAsync(user.Id, default)).Dispose();
            }

            answer = (await http.PostAsync("/mcp", new StringContent("{}"))).StatusCode;
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, answer);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync("/api/v3/repos/ikiside/yok/statuses/x", new StringContent("{}"))).StatusCode);
    }

    [Fact]
    public void Failed_logins_do_not_fill_the_log()
    {
        var (time, lines) = (new ManualTime(), new Lines());
        var log = new TokenFailureLog(time, lines);
        for (var i = 0; i < 1000; i++)
        {
            log.Add("Git", IPAddress.Loopback);
        }

        Assert.Equal(TokenFailureLog.PerMinute, lines.All.Count);
        time.Advance(TimeSpan.FromMinutes(1));
        log.Add("MCP", IPAddress.Loopback);
        Assert.Equal(TokenFailureLog.PerMinute + 2, lines.All.Count);
        Assert.Contains($"{1000 - TokenFailureLog.PerMinute} more", lines.All[^2]);
        Assert.Contains("MCP login failed from 127.0.0.1", lines.All[^1]);
    }

    [Fact]
    public async Task A_body_that_comes_too_slowly_is_not_waited_for()
    {
        await using var body = new LimitedStream(new Drip(), long.MaxValue, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAsync<ClientSilentException>(() => body.CopyToAsync(Stream.Null)).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(body.BytesRead > 0);
    }

    private sealed class Lines : ILogger<TokenFailureLog>
    {
        public List<string> All { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => All.Add(formatter(state, exception));
    }

    /// <summary>A byte now and then, and never an end.</summary>
    private sealed class Drip : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(20, cancellationToken);
            return 1;
        }
    }
}
