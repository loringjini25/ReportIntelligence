using ReportIntelligence.AI;
using ReportIntelligence.Data;

namespace ReportIntelligence.Web;

internal sealed class AiInvestigationWorker(IServiceScopeFactory scopeFactory, AiOptions options,
    ILogger<AiInvestigationWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.PollSeconds <= 0) return;
        var interval = TimeSpan.FromSeconds(Math.Clamp(options.PollSeconds, 1, 60));
        var nextAutomaticCheck = DateTimeOffset.MinValue;
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<AiInvestigations>();
                if (options.AutomaticEnabled && DateTimeOffset.UtcNow >= nextAutomaticCheck)
                {
                    nextAutomaticCheck = DateTimeOffset.UtcNow.AddMinutes(1);
                    await service.CheckAutomaticAsync(stoppingToken);
                }
                await service.ProcessNextAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                log.LogWarning("AI work paused after a workspace error of type {ErrorType}.", ex.GetType().Name);
            }
        }
    }
}
