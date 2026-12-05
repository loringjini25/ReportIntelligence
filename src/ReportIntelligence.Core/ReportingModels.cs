using System.Text.Json.Serialization;

namespace ReportIntelligence.Core;

[JsonConverter(typeof(JsonStringEnumConverter<SourceKind>))]
public enum SourceKind { PbixFile, PbipProject, RdlFile, SsrsProject, Directory, NetworkShare, PowerBiWorkspace, SsrsServer, PowerBiReportServer }
[JsonConverter(typeof(JsonStringEnumConverter<InspectionOperation>))]
public enum InspectionOperation { Discovery, Metadata, Definition, SemanticModel, Visuals, StaticValidation, RuntimeValidation, Dependencies, VersionComparison, QueryExecution, Rendering }
public sealed record ProviderCapability(InspectionOperation Operation, bool Supported, string Detail);
public sealed record ReportComponent(string Id, string Kind, string Name, string? ParentId, string Definition,
    string Language, string Source, string Location, string Ownership = "Report");
public sealed record ReportDependency(string From, string? To, string Reference, string Relationship,
    string Evidence, bool Verified);
public sealed record InspectionFinding(string Severity, string Component, string Evidence, string Description,
    decimal Confidence, string ValidationType, string Limitations, string NextStep);
public sealed record InspectionResult(string Provider, string SchemaVersion, IReadOnlyList<ReportComponent> Components,
    IReadOnlyList<ReportDependency> Dependencies, IReadOnlyList<InspectionFinding> Findings,
    IReadOnlyList<ProviderCapability> Capabilities, IReadOnlyList<string> Limitations,
    IReadOnlyList<string> CompleteKinds, bool LiveModel = false, bool ReportDefinition = false);
public sealed record SnapshotInfo(Guid Id, string ReportId, string Version, string Hash, string? Revision,
    DateTimeOffset InspectedAt, string Provider, string SchemaVersion);
public sealed record ComponentChange(string Kind, string Name, string Change, string? Before, string? After);
public sealed record SnapshotComparison(Guid Before, Guid After, Page<ComponentChange> Changes, IReadOnlyList<string> Limitations);
public sealed record RegisteredReport(string Id, string Name, ReportFormat Format, Guid SourceId, string Environment,
    string BusinessArea, string Developer, string Description, string[] Aliases, string[] Conversations,
    string? SemanticModel, string? Workspace, string? Server, SnapshotInfo? Current);
public sealed record InspectionOverview(RegisteredReport Report, SnapshotInfo Snapshot,
    IReadOnlyList<ProviderCapability> Capabilities, IReadOnlyList<string> Limitations, bool LiveModel, bool ReportDefinition);
public sealed record RequestComponentEvidence(string RequestId, string ReportId, Guid SnapshotId, string ComponentId, string Reason);
