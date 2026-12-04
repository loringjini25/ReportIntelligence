using ReportIntelligence.Application;

namespace ReportIntelligence.Data;

internal sealed class TeamsConnection
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid TenantId { get; init; }
    public Guid OwnerId { get; init; }
    public TeamsConnectionKind Kind { get; init; }
    public string Name { get; set; } = "";
    public bool Connected { get; set; }
    public string? ProtectedCredential { get; set; }
    public int Revision { get; set; }
}

internal sealed class TeamsConversation
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid ConnectionId { get; init; }
    public string SourceKey { get; init; } = "";
    public string ExternalId { get; init; } = "";
    public string? TeamId { get; init; }
    public string Name { get; set; } = "";
    public TeamsKind Kind { get; init; }
    public bool Enabled { get; set; }
    public bool Scheduled { get; set; }
    public int HistoryDays { get; set; }
    public int IntervalMinutes { get; set; }
    public DateTimeOffset? NextDue { get; set; }
    public DateTimeOffset? RetryNotBefore { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public Guid? LeaseRunId { get; set; }
    public int Revision { get; set; }

    public TeamsSource Source() => new(Kind, ExternalId, Name, TeamId);
}

public sealed class ConversationResourceGrant
{
    public Guid ConversationId { get; init; }
    public Guid TenantId { get; init; }
    public Guid ObjectId { get; init; }
}

internal sealed class TeamsMessage
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid ConversationId { get; init; }
    public string SourceKey { get; init; } = "";
    public string ExternalId { get; init; } = "";
    public string? ParentId { get; init; }
    public string Author { get; set; } = "";
    public string Text { get; set; } = "";
    public string? WebUrl { get; set; }
    public DateTimeOffset Created { get; init; }
    public DateTimeOffset Modified { get; set; }
    public DateTimeOffset? Deleted { get; set; }
    public int Version { get; set; }
}

internal sealed class TeamsMessageVersion
{
    public Guid MessageId { get; init; }
    public int Version { get; init; }
    public DateTimeOffset Modified { get; init; }
    public bool Deleted { get; init; }
    public string Text { get; init; } = "";
    public string Author { get; init; } = "";
}

internal sealed class TeamsMessageAttachment
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid MessageId { get; init; }
    public int Version { get; init; }
    public string ExternalId { get; init; } = "";
    public string Name { get; init; } = "";
    public string ContentType { get; init; } = "";
    public bool Hosted { get; init; }
}

internal sealed class TeamsCheckpoint
{
    public Guid ConversationId { get; init; }
    public DateTimeOffset Watermark { get; set; }
    public DateTimeOffset LastSuccess { get; set; }
}

internal sealed class TeamsSyncRun
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid ConversationId { get; init; }
    public DateTimeOffset Started { get; init; }
    public DateTimeOffset? Completed { get; set; }
    public string State { get; set; } = "Running";
    public int Messages { get; set; }
    public int Requests { get; set; }
    public string? Error { get; set; }
}

internal sealed class TeamsRequestMetadata
{
    public string InvestigationId { get; init; } = "";
    public Guid ConversationId { get; init; }
    public Guid OriginMessageId { get; init; }
    public DateTimeOffset Reported { get; init; }
    public DateTimeOffset? LastClarification { get; set; }
    public IntakeStatus Intake { get; set; }
    public string CandidateJson { get; set; } = "[]";
    public string MissingInformation { get; set; } = "";
    public bool InvestigationOutdated { get; set; }
    public string? MergedInto { get; set; }
    public string? ExpectedBehavior { get; set; }
    public string DatesJson { get; set; } = "[]";
    public DateOnly? ResolvedEffectiveDate { get; set; }
    public int Version { get; set; }
}

internal sealed class ChangeRequestMessage
{
    public string InvestigationId { get; init; } = "";
    public Guid MessageId { get; init; }
}

internal sealed class RequestClarification
{
    public string InvestigationId { get; init; } = "";
    public Guid MessageId { get; init; }
    public int MessageVersion { get; init; }
    public DateTimeOffset Created { get; init; }
    public string Text { get; init; } = "";
    public bool Conflict { get; init; }
}

internal sealed class RequestClassificationResult
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string InvestigationId { get; init; } = "";
    public Guid MessageId { get; init; }
    public int MessageVersion { get; init; }
    public DateTimeOffset ClassifiedAt { get; init; }
    public RequestCategory Category { get; init; }
    public decimal Confidence { get; init; }
    public string Producer { get; init; } = "";
    public string Language { get; init; } = "";
    public string EvidenceJson { get; init; } = "[]";
}