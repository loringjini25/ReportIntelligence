using ReportIntelligence.Core;

namespace ReportIntelligence.Application;

public interface IAiInvestigationRead
{
    Task<IReadOnlyList<AiProviderStatus>> ProvidersAsync(CancellationToken token);
    Task<Page<AiRunInfo>> RunsAsync(string? request, AiRunState? state, int offset, CancellationToken token);
    Task<AiRunResults?> ResultsAsync(Guid id, CancellationToken token);
    Task<Page<AgentExecutionResult>> StagesAsync(Guid id, int offset, CancellationToken token);
    Task<Page<AiEvidence>> EvidenceAsync(Guid id, int offset, CancellationToken token);
    Task<Page<AiUsageInfo>> UsageAsync(Guid id, int offset, CancellationToken token);
    Task<Page<BusinessRuleInfo>> RulesAsync(string? report, string? search, int offset, CancellationToken token);
}
