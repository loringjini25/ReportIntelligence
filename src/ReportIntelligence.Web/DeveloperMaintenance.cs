using ReportIntelligence.Data;

namespace ReportIntelligence.Web;

internal sealed class DeveloperMaintenance(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<DeveloperMaintenance> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = configuration.GetValue("Developer:PollSeconds", 30);
        if (seconds <= 0) return;
        using var ticker = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 120)));
        while (await ticker.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<DeveloperWorkspace>();
                await service.PurgeExpiredExportsAsync(stoppingToken);
                await service.ProcessSummaryAsync(scope.ServiceProvider.GetRequiredService<AiWorkerIdentity>(), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { log.LogWarning("Developer maintenance paused after {ErrorType}", ex.GetType().Name); }
        }
    }
}
