using System.Text.Json.Serialization;
using ReportIntelligence.Core;

namespace ReportIntelligence.Application;

[JsonConverter(typeof(JsonStringEnumConverter<TeamsKind>))]
public enum TeamsKind { Chat, Group, Channel }
[JsonConverter(typeof(JsonStringEnumConverter<TeamsConnectionKind>))]
public enum TeamsConnectionKind { Demo, Delegated, ResourceSpecific }
[JsonConverter(typeof(JsonStringEnumConverter<RequestCategory>))]
public enum RequestCategory
{
    ReportedBug, IncorrectCalculation, MissingData, DuplicateData, BusinessRuleChange, NewReportRequirement,
    DaxIssue, SqlIssue, SsrsExpressionIssue, ParameterIssue, ReportLayoutIssue, ReportExecutionIssue, ExportIssue,
    PerformanceIssue, RefreshIssue, Clarification, GeneralQuestion, NoDevelopmentAction
}
[JsonConverter(typeof(JsonStringEnumConverter<IntakeStatus>))]
public enum IntakeStatus { New, NeedsClarification, Confirmed, Rejected, Merged }
public enum IntakeAction { Confirm, Reject, Correct, Merge }

public sealed record TeamsSource(TeamsKind Kind, string ExternalId, string Name, string? TeamId = null)
{
    public string Key => $"{Kind}/{TeamId}/{ExternalId}";
}

public sealed record GraphAttachment(string ExternalId, string Name, string ContentType, bool Hosted = false);
public sealed record TeamsImage(byte[] Content, string ContentType);
public sealed record GraphMessage(
    string ExternalId, string? ParentId, string Author, DateTimeOffset Created, DateTimeOffset Modified,
    DateTimeOffset? Deleted, string Text, string? WebUrl, IReadOnlyList<GraphAttachment> Attachments)
{
    public string Key => ParentId is null ? ExternalId : $"{ParentId}/{ExternalId}";
}

public sealed record TeamsBatch(IReadOnlyList<GraphMessage> Messages, DateTimeOffset Watermark);
public sealed record GraphCredential(string AccessToken, string? RefreshToken, DateTimeOffset Expires);
public interface ITeamsGraph
{
    Task<IReadOnlyList<TeamsSource>> DiscoverAsync(string token, CancellationToken cancellationToken);
    Task<TeamsBatch> ReadAsync(TeamsSource source, string token, DateTimeOffset historyStart,
        DateTimeOffset? checkpoint, CancellationToken cancellationToken);
    Task ProbeAsync(TeamsSource source, string token, CancellationToken cancellationToken) => Task.CompletedTask;
    Task<TeamsImage?> HostedImageAsync(TeamsSource source, string token, string message, string? parent, string hostedId,
        CancellationToken cancellationToken) => Task.FromResult<TeamsImage?>(null);
}
public sealed class TeamsGraphException(string reason, TimeSpan? retryAfter = null) : Exception(reason)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
public interface ITeamsTokenExchange
{
    Task<GraphCredential> RefreshAsync(string refreshToken, CancellationToken cancellationToken);
    Task<GraphCredential> ApplicationAsync(CancellationToken cancellationToken);
}
public interface ITeamsCredentialProtector
{
    string Protect(GraphCredential credential);
    GraphCredential Unprotect(string value);
}

public sealed record ClassificationInput(string Text, bool IsReply, IReadOnlyList<string> Evidence, IReadOnlyList<string>? PriorDates = null);
public sealed record RequestClassification(RequestCategory Category, decimal Confidence, string Producer,
    string Language, IReadOnlyList<string> Evidence, IReadOnlyList<string> EffectiveDates, bool Conflicting);
public interface IRequestClassificationService
{
    RequestClassification Classify(ClassificationInput input);
}
public sealed record ReportCandidate(string Id, string Name, ReportFormat Format, IReadOnlyList<string> Reasons);
public interface IReportMatcher
{
    IReadOnlyList<ReportCandidate> Match(string text, string conversation);
}

public sealed record TeamsConversationItem(Guid Id, string Name, TeamsKind Kind, bool Enabled, bool Scheduled,
    int HistoryDays, int IntervalMinutes, DateTimeOffset? LastSuccess);
public sealed record TeamsMessageItem(Guid Id, Guid ConversationId, string SourceId, string? ReplyTo, string Author,
    DateTimeOffset Created, DateTimeOffset Modified, bool Deleted, string Text, string? SourceUrl);
public sealed record TeamsMessageVersionItem(int Version, DateTimeOffset Modified, bool Deleted, string Text, string Author);
public sealed record TeamsAttachmentItem(string Name, string ContentType, Guid? PreviewId = null);
public sealed record TeamsMessageDetail(TeamsMessageItem Message, IReadOnlyList<TeamsMessageVersionItem> Versions,
    IReadOnlyList<TeamsAttachmentItem> Attachments);
public sealed record TeamsContext(TeamsConversationItem Conversation, Page<TeamsMessageItem> Messages);
public sealed record TeamsSyncItem(Guid ConversationId, DateTimeOffset Started, DateTimeOffset? Completed,
    string State, int Messages, int Requests, string? Error);
public sealed record TeamsFilters(string? Text = null, string? Author = null, DateTimeOffset? From = null,
    DateTimeOffset? To = null, string? RequestId = null, string? ReportId = null, RequestCategory? Category = null);
public sealed record TeamsClarification(Guid MessageId, DateTimeOffset Date, string Text, bool Conflict);
public sealed record TeamsRequestItem(string Id, string Title, string Description, string Requester, Guid ConversationId,
    DateTimeOffset Reported, DateTimeOffset? LastClarification, string? ReportId, ReportFormat? Format,
    RequestCategory Category, decimal Confidence, string Producer, string Language, int Priority, IntakeStatus Status,
    string MissingInformation, bool InvestigationOutdated, string CurrentBehavior, string? ExpectedBehavior,
    IReadOnlyList<string> Filters, IReadOnlyList<string> Parameters, IReadOnlyList<string> EffectiveDates,
    IReadOnlyList<ReportCandidate> Candidates, string? MergedInto, int Version, DateOnly? ResolvedEffectiveDate,
    IReadOnlyList<string> ClassificationEvidence);

public interface ITeamsRead
{
    Task<Page<TeamsConversationItem>> ConversationsAsync(int offset, int limit, CancellationToken token);
    Task<TeamsContext?> ContextAsync(Guid conversation, TeamsFilters filters, int offset, int limit, CancellationToken token);
    Task<Page<TeamsMessageItem>> MessagesAsync(Guid? conversation, TeamsFilters filters, int offset, int limit, CancellationToken token);
    Task<TeamsMessageDetail?> MessageAsync(Guid message, CancellationToken token);
    Task<Page<TeamsMessageItem>> RequestMessagesAsync(string request, int offset, int limit, CancellationToken token);
    Task<Page<TeamsClarification>> ClarificationsAsync(string request, int offset, int limit, CancellationToken token);
    Task<Page<TeamsRequestItem>> RequestsAsync(string? report, int offset, int limit, CancellationToken token);
    Task<TeamsRequestItem?> RequestAsync(string request, CancellationToken token);
    Task<Page<TeamsSyncItem>> RunsAsync(Guid? conversation, int offset, int limit, CancellationToken token);
}