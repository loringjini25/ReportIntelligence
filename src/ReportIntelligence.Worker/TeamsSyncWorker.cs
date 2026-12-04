using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ReportIntelligence.Data;

namespace ReportIntelligence.Worker;

public sealed class TeamsSyncWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<TeamsSyncWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await RunDueAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception) { log.LogWarning("Teams scheduler tick failed; synchronization will be retried on the next tick"); }
        }
    }

    public async Task RunDueAsync(CancellationToken token)
    {
        await using var query = scopes.CreateAsyncScope();
        var due = await query.ServiceProvider.GetRequiredService<TeamsSync>().DueAsync(token);
        foreach (var id in due)
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TeamsSync>().ScheduledAsync(id, token);
        }
    }
}