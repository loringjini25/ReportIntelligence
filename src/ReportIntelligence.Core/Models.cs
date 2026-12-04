using System.Text.Json.Serialization;

namespace ReportIntelligence.Core;

[JsonConverter(typeof(JsonStringEnumConverter<ReportFormat>))]
public enum ReportFormat { PBIX, PBIP, RDL }

public sealed record Evidence(string Kind, string Component, string Detail);

public sealed record ReportSummary(string Id, string Name, ReportFormat Format, string Coverage);

public sealed record ReportInspection(
    ReportSummary Report, IReadOnlyList<Evidence> Evidence, IReadOnlyList<string> Limitations);

[JsonConverter(typeof(JsonStringEnumConverter<ReviewStatus>))]
public enum ReviewStatus { Pending, Approved, Rejected, RevisionRequested, NeedsClarification }
public enum ReviewDecision { Approve, Reject, RequestRevision }

public sealed record RequestSummary(string Id, string Title, string ReportId, int Priority, ReviewStatus Status, bool FromTeams = false);

public sealed record Investigation(
    RequestSummary Request, string OriginalMessage, string Finding, string? Before, string? Proposed,
    string Validation, string Risk, int Version, IReadOnlyList<ReviewEvent> History, bool PotentiallyOutdated = false);

public sealed record ReviewEvent(int Version, ReviewStatus Status, string Actor, DateTimeOffset At);

public sealed record Page<T>(IReadOnlyList<T> Items, int? NextOffset);

public sealed record SystemStatus(string Mode, string SourceAccess, bool TeamsConnected, string[] SupportedFormats);