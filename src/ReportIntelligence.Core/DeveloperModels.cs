using System.Text.Json.Serialization;

namespace ReportIntelligence.Core;

[JsonConverter(typeof(JsonStringEnumConverter<WorkStatus>))]
public enum WorkStatus { PendingReview, Clarification, FurtherInvestigation, Revision, Rejected, AwaitingImplementation, AwaitingValidation, ValidationFailed, ValidationInconclusive, Validated, Closed, Deferred, Cancelled, Duplicate, Reopened, Superseded, Outdated, ApprovedRecommendation }
[JsonConverter(typeof(JsonStringEnumConverter<WorkAction>))]
public enum WorkAction { Approve, Reject, Clarify, Investigate, Revise, Comment, Prioritize, Defer, Cancel, Duplicate, Reopen, Close, Supersede }
[JsonConverter(typeof(JsonStringEnumConverter<ReviewTarget>))]
public enum ReviewTarget { Investigation, Change, Finding, Risk, Scenario }
[JsonConverter(typeof(JsonStringEnumConverter<WorkPriority>))]
public enum WorkPriority { Critical = 1, High, Medium, Low }
[JsonConverter(typeof(JsonStringEnumConverter<ValidationState>))]
public enum ValidationState { NotExecuted, Passed, Failed, PartiallyPassed, Inconclusive, Blocked, NotApplicable }
[JsonConverter(typeof(JsonStringEnumConverter<ValidationOrigin>))]
public enum ValidationOrigin { Manual, Imported, ApprovedSqlServer }
[JsonConverter(typeof(JsonStringEnumConverter<ValueKind>))]
public enum ValueKind { Text, Number, Percentage, Money, Count, Date }
[JsonConverter(typeof(JsonStringEnumConverter<FeedbackKind>))]
public enum FeedbackKind { Correct, Incorrect, PartiallyCorrect, BusinessInterpretation, ReportIdentification, Component, MissingDependency, UnnecessaryChange, InsufficientEvidence, ProposedCode, MissingValidation }
public sealed record ReviewEntry(long Sequence, int InvestigationVersion, int ProposalVersion, ReviewTarget Target, string TargetId,
    string Decision, string Previous, string Current, string Actor, DateTimeOffset At, string Comment, string[] Evidence,
    string? Component = null, string? Snapshot = null, string? Fingerprint = null);
public sealed record DeveloperTask(Guid RunId, string ChangeId, string RequestId, int InvestigationVersion, int Revision,
    string ReportId, string Report, ReportFormat? Format, string? Environment, string Component, string Language, WorkStatus Status,
    WorkPriority SuggestedPriority, WorkPriority? ConfirmedPriority, int Order, string? Developer, DateOnly? Due,
    string Action, string[] Dependencies, string[] Validation, bool Stale)
{
    public string Complexity { get; init; } = "Review required";
    public string[] Prerequisites { get; init; } = [];
}
public sealed record ManualImplementation(DateTimeOffset ImplementedAt, string ImplementedBy, string Environment, string Description,
    string? ActualCode, string? SourceReference, string? Revision, string? ReportVersion, string? ObjectVersion, string? Notes, string? Deviations,
    Guid? Snapshot, string? Fingerprint);
public sealed record ImplementationView(DateTimeOffset Recorded, ManualImplementation Implementation, string Match, CodeComparison? Comparison);
public sealed record ValidationCheck(string Id, string Description, string Expected, string? Preconditions, string? Parameters,
    string? Filters, string? Slicers, string? Dataset, ValueKind Method, decimal Tolerance, string? Environment, string? ReportVersion,
    string[] Evidence);
public sealed record ValidationObservation(string CheckId, ValidationState State, ValidationOrigin Origin, DateTimeOffset? ExecutedAt,
    string? ExecutedBy, string? Actual, string? Evidence, string? Limitation, ValidationComparison? Comparison, Guid? ControlledSource = null);
public sealed record ValidationComparison(int Matching, int Changed, int Missing, int Additional, int Duplicate, int Incompatible,
    string[] Details, bool Incomplete = false)
{
    public bool Matches => !Incomplete && Changed + Missing + Additional + Duplicate + Incompatible == 0 && Matching > 0;
}
public sealed record RegressionDefinition(Guid Id, string ReportId, string? Component, ValidationCheck Check, DateTimeOffset Created);
public sealed record FeedbackNote(FeedbackKind Kind, string Explanation, string? Corrected, string? Alternative, Guid? Rule,
    string[] Evidence, bool ApprovedForReuse);
public sealed record FeedbackEntry(Guid RunId, int Version, string Provider, string? Model, string Actor, DateTimeOffset At, FeedbackNote Note);
public sealed record DeveloperRequest(string Id, string Title, string ReportId, string? Report, ReportFormat? Format,
    int Priority, string? Category, string State, DateTimeOffset? Reported, string? BusinessArea, string? Environment,
    Guid? Conversation, string? Requester, string? Developer);
public sealed record DeveloperFilter(DateOnly? From = null, DateOnly? To = null, int? Priority = null, string? Report = null,
    ReportFormat? Format = null, string? BusinessArea = null, string? Environment = null, Guid? Conversation = null,
    string? Requester = null, string? Developer = null, AiRunState? Investigation = null, WorkStatus? Status = null,
    ValidationState? Validation = null, string? Group = null, int Offset = 0);
public sealed record DeveloperSummary(DateOnly From, DateOnly Through, string TimeZone, Dictionary<string, int> Counts,
    DeveloperTask[] HighPriority, Dictionary<string, int> Reports, Dictionary<string, int> Categories,
    Dictionary<string, int> Objects, bool Limited);
public sealed record DeveloperOverview(Page<DeveloperRequest> Requests, Page<DeveloperTask> Tasks, DeveloperSummary Summary);
public sealed record ChangeDetail(DeveloperTask Task, ProposedModification Proposal, ImplementationView[] Implementations,
    ValidationCheck[] Plan, ValidationObservation[] Results, ReviewEntry[] History);
public sealed record KnowledgeDocumentInfo(Guid Id, Guid Series, int Version, string Title, string Format, string ReportId,
    Guid? Rule, Guid? Investigation, string Fingerprint, bool Incomplete, string Owner, DateTimeOffset Created);
public sealed record KnowledgeEvidence(KnowledgeDocumentInfo Document, string Text, int? NextOffset);
public sealed record RuleComparison(BusinessRuleInfo Before, BusinessRuleInfo After, string[] Differences);
