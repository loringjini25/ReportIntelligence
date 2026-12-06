using System.Text.Json.Serialization;

namespace ReportIntelligence.Core;

[JsonConverter(typeof(JsonStringEnumConverter<AiProviderKind>))]
public enum AiProviderKind { Deterministic, Mock, OpenAI, AzureOpenAI, Anthropic, Ollama, OpenAICompatible }
[JsonConverter(typeof(JsonStringEnumConverter<DataClassification>))]
public enum DataClassification { Synthetic, Internal, Confidential, Restricted }
[JsonConverter(typeof(JsonStringEnumConverter<AiScope>))]
public enum AiScope { Complete, Dax, PowerQuery, SsrsExpression, Sql, Dependencies, BusinessRules, Layout, SelectedComponents, EnvironmentComparison }
[JsonConverter(typeof(JsonStringEnumConverter<AiStage>))]
public enum AiStage { Authorization, Conversation, Business, ReportIdentification, EvidenceCollection, PowerBi, Ssrs, DatabaseRepository, Impact, QualityAssurance, Recommendation }
[JsonConverter(typeof(JsonStringEnumConverter<AiRunState>))]
public enum AiRunState { Queued, Running, NeedsClarification, Incomplete, Failed, Cancelled, PendingReview, Approved, Rejected, RevisionRequested, Outdated }
[JsonConverter(typeof(JsonStringEnumConverter<EvidenceKind>))]
public enum EvidenceKind { Request, TeamsMessage, Report, ReportComponent, DatabaseObject, RepositoryFile, Dependency, Impact, BusinessRule, ReportComparison, ReviewerFeedback }
[JsonConverter(typeof(JsonStringEnumConverter<RuleLifecycle>))]
public enum RuleLifecycle { Draft, Proposed, PendingApproval, Approved, Superseded, Retired, Rejected }
[JsonConverter(typeof(JsonStringEnumConverter<FindingStatus>))]
public enum FindingStatus { ConfirmedSourceObservation, SupportedStaticFinding, InferredRootCause, PotentialIssue, RequiresClarification, InsufficientEvidence, UnsupportedCapability, NotTested }
public sealed record AiEvidence(string Id, EvidenceKind Kind, string ResourceId, string Snapshot, string Location,
    string Fingerprint, string AuthorizationScope, DataClassification Classification, DateTimeOffset RetrievedAt,
    string Name, string Content, string Language, string Limitation, bool Complete, string? ParentId = null)
{
    public string? SourceReference { get; init; }
}
public sealed record ConversationAnalysisResult(string Language, string Classification, string CurrentBehavior, string? ExpectedBehavior, decimal Confidence,
    string[] EvidenceIds);
public sealed record BusinessAnalysisResult(string[] RuleIds, DateOnly? EffectiveDate, string[] AcceptanceCriteria, bool PreserveHistory);
public sealed record ReportIdentificationResult(string ReportId, string[] Candidates, string? Snapshot, string[] ComponentIds);
public sealed record TechnicalFinding(string Id, string Description, FindingStatus Status, string[] EvidenceIds, decimal Confidence);
public sealed record RootCauseAssessment(string FindingId, string Explanation, string[] EvidenceIds);
public sealed record RegressionRisk(string Description, string[] EvidenceIds);
public sealed record ValidationScenario(string Description, string ExpectedResult, string[] EvidenceIds);
public sealed record ClarificationRequirement(string Question, string[] EvidenceIds);
public sealed record ModelChange(string TargetEvidenceId, string FindingId, string RequirementEvidenceId, string Replacement, string Explanation,
    string[] DependencyEvidenceIds, string[] ValidationDescriptions, int Priority);
public sealed record ModelRecommendation(string Summary, TechnicalFinding[] Findings, RootCauseAssessment[] RootCauses,
    ModelChange[] Changes, RegressionRisk[] Risks, ValidationScenario[] Validation, ClarificationRequirement[] Clarifications, string[] Checklist);
public sealed record ProposedModification(string Id, string TargetEvidenceId, string FindingId, string RequirementEvidenceId,
    string Existing, string Replacement, string Explanation, string[] DependencyEvidenceIds, string[] ValidationDescriptions, int Priority,
    string Component, string Source, string Snapshot, string Fingerprint, string Language)
{
    public string? ReportId { get; init; }
    public ReportFormat? Format { get; init; }
    public string? Environment { get; init; }
    public FindingStatus Verification => FindingStatus.NotTested;
}
public sealed record CodeComparison(string ChangeId, string Existing, string Proposed, string[] RemovedLines, string[] AddedLines, int FirstChangedLine)
{
    public static CodeComparison From(ProposedModification change)
    {
        var before = change.Existing.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var after = change.Replacement.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var start = 0;
        while (start < before.Length && start < after.Length && before[start] == after[start]) start++;
        var suffix = 0;
        while (suffix < before.Length - start && suffix < after.Length - start &&
            before[before.Length - 1 - suffix] == after[after.Length - 1 - suffix]) suffix++;
        return new(change.Id, change.Existing, change.Replacement, before.Skip(start).Take(before.Length - start - suffix).Take(50).ToArray(),
            after.Skip(start).Take(after.Length - start - suffix).Take(50).ToArray(), start + 1);
    }
}
public sealed record InvestigationSummary(string Summary, TechnicalFinding[] Findings, RootCauseAssessment[] RootCauses,
    ProposedModification[] Changes, RegressionRisk[] Risks, ValidationScenario[] Validation, ClarificationRequirement[] Clarifications, string[] Checklist);
public sealed record AiRunInfo(Guid Id, string RequestId, int Version, AiRunState State, AiStage Stage, string Provider,
    AiScope Scope, string Origin, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, bool Outdated, string? Issue);
public sealed record AgentExecutionResult(AiStage Stage, string Status, string Output, string[] EvidenceIds, int Attempt, DateTimeOffset At);
public sealed record AiUsageInfo(string Provider, string Model, AiStage Stage, int? ReportedInput, int? ReportedOutput, int InputEstimate,
    decimal? EstimatedCost, decimal ReservedCost, long Milliseconds, string Status);
public sealed record AiProviderStatus(string Id, string Name, AiProviderKind Kind, string Model, bool Enabled, bool Local,
    string StructuredOutput, bool ModelDiscovery, bool ReportedUsage, bool ToolCalling, bool Streaming, bool Images, bool Cancellation,
    int InputLimit, int OutputLimit, string? CostCurrency);
public sealed record BusinessRuleInfo(Guid Id, Guid Series, int Version, string ReportId, string? ComponentId, string? TechnicalObjectId,
    string Title, string Description, string Calculation, DateOnly? Starts, DateOnly? Ends, bool Approved, string Owner,
    string Source, DataClassification Classification)
{
    public RuleLifecycle State { get; init; }
    public string? Area { get; init; }
    public string? Category { get; init; }
    public DateTimeOffset? Created { get; init; }
    public DateTimeOffset? Reviewed { get; init; }
}
public sealed record AiRunResults(AiRunInfo Run, InvestigationSummary? Recommendation);
