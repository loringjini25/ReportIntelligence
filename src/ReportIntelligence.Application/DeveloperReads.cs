using ReportIntelligence.Core;

namespace ReportIntelligence.Application;

public interface IDeveloperRead
{
    Task<DeveloperOverview> OverviewAsync(DeveloperFilter filter, string? zone, CancellationToken token);
    Task<DeveloperSummary> SummaryAsync(DateOnly? from, DateOnly? through, string? zone, bool weekly, CancellationToken token);
    Task<Page<DeveloperTask>> TasksAsync(DeveloperFilter filter, CancellationToken token);
    Task<ChangeDetail?> ChangeAsync(Guid run, string change, CancellationToken token);
    Task<Page<ReviewEntry>> ReviewHistoryAsync(Guid run, int offset, CancellationToken token);
    Task<Page<FeedbackEntry>> FeedbackAsync(Guid run, int offset, CancellationToken token);
    Task<Page<RegressionDefinition>> RegressionAsync(string report, int offset, CancellationToken token);
    Task<Page<KnowledgeDocumentInfo>> KnowledgeAsync(string? report, string? search, int offset, CancellationToken token);
    Task<KnowledgeEvidence?> KnowledgeEvidenceAsync(Guid id, int offset, CancellationToken token);
    Task<Page<BusinessRuleInfo>> RuleHistoryAsync(Guid series, int offset, CancellationToken token);
    Task<RuleComparison?> CompareRulesAsync(Guid before, Guid after, CancellationToken token);
}
