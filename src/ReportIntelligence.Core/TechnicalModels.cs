using System.Text.Json.Serialization;

namespace ReportIntelligence.Core;

[JsonConverter(typeof(JsonStringEnumConverter<TechnicalKind>))]
public enum TechnicalKind { SqlServer, Oracle, SyntheticDatabase, Git, GitHub, Svn, VisualSvn, Directory, NetworkShare }

[JsonConverter(typeof(JsonStringEnumConverter<Resolution>))]
public enum Resolution { Catalog, Parsed, Inferred, Unresolved, External, Dynamic, Inaccessible, Associated }

public sealed record TechnicalSourceInfo(Guid Id, string Name, TechnicalKind Kind, string Environment,
    string BusinessArea, string Developer, bool Enabled, string[] Capabilities, string[] Limitations);
public sealed record TechnicalNode(string Id, Guid SourceId, string Name, string Scope, string Kind,
    string Environment, Guid? VersionId, string? ReportId = null, ReportFormat? Format = null);
public sealed record TechnicalProperty(string Category, string Name, string Value);
public sealed record TechnicalReference(string? Scope, string Name, string Type, Resolution Resolution, string Evidence,
    string? ExternalLocation = null);
public sealed record TechnicalVersion(Guid Id, string ResourceId, string Revision, string Hash, DateTimeOffset Inspected,
    DateTimeOffset? Modified, bool DefinitionAvailable);
public sealed record TechnicalDefinition(TechnicalNode Object, TechnicalVersion Version, string? Code, int? NextOffset,
    Page<TechnicalProperty> Metadata, string[] Limitations);
public sealed record TechnicalComparison(TechnicalVersion Before, TechnicalVersion After, string Status,
    int? FirstChangedLine, string? BeforeCode, string? AfterCode, Page<ComponentChange> Metadata);
public sealed record TechnicalEdge(string From, string? To, string Type, Resolution Resolution, decimal Confidence,
    string Evidence, Guid Version, string Environment);
public sealed record DependencyPath(TechnicalNode Node, IReadOnlyList<TechnicalEdge> Edges);
public sealed record TechnicalGraph(TechnicalNode? Root, Page<DependencyPath> Paths, bool Incomplete, string[] Limitations);
public sealed record TechnicalRequest(string RequestId, Page<TechnicalNode> Evidence, IReadOnlyList<RequestComponentEvidence> Components,
    bool PotentiallyOutdated);
public sealed record TechnicalRun(DateTimeOffset At, string Operation, string Status);
