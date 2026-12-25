using JustGitNet.Data;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Outside;

/// <summary>Picks up what a stop of the server has interrupted. It runs with the server only, not with an admin command beside it.</summary>
public sealed class OutsideStart(IServiceScopeFactory scopes) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.RepoImports.Where(i => i.Error == null).ExecuteUpdateAsync(
            set => set.SetProperty(i => i.Error, "İçe aktarma sürerken sunucu yeniden başladı. Yeniden deneyin."), ct);
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
