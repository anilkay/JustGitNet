using System.Collections.Concurrent;
using JustGitNet.Outside;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace JustGitNet.Tests;

/// <summary>An application that may call this computer, so that tests need no other.</summary>
public sealed class OutsideFixture : AppFixture
{
    public OutsideFixture() => With("JustGitNet:AllowedPrivateNetworks:0", "127.0.0.0/8");

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        Services.GetRequiredService<WebhookTiming>().Pauses = [TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20)];
    }
}

public sealed record Received(string Path, IHeaderDictionary Headers, string Body);

/// <summary>Somebody else's server.</summary>
public sealed class Receiver : IAsyncDisposable
{
    private readonly WebApplication _app;

    private Receiver(WebApplication app) => _app = app;

    public BlockingCollection<Received> Messages { get; } = [];

    /// <summary>The answer to each request, by its number.</summary>
    public Func<int, HttpContext, Task> Answer { get; set; } = (_, _) => Task.CompletedTask;

    public string Url => _app.Urls.First();

    public static async Task<Receiver> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var receiver = new Receiver(builder.Build());
        var count = 0;
        receiver._app.Run(async context =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync();
            var number = Interlocked.Increment(ref count);
            await receiver.Answer(number, context);
            receiver.Messages.Add(new Received(context.Request.Path, new HeaderDictionary(context.Request.Headers.ToDictionary()), body));
        });
        await receiver._app.StartAsync();
        return receiver;
    }

    public async Task<Received> NextAsync() =>
        await Task.Run(() => Messages.TryTake(out var message, TimeSpan.FromSeconds(20)) ? message : throw new TimeoutException("Nothing arrived."));

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}

public static class Eventually
{
    /// <summary>For what happens after the answer to a request.</summary>
    public static async Task<T> GetAsync<T>(Func<Task<T>> read, Func<T, bool> isDone, int seconds = 30)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); ; await Task.Delay(50))
        {
            var value = await read();
            if (isDone(value) || DateTime.UtcNow > end)
            {
                Assert.True(isDone(value), $"It did not happen in time: {value}");
                return value;
            }
        }
    }
}
