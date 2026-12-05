using ReportIntelligence.Core;

namespace ReportIntelligence.Application;

public interface ITechnicalRead
{
    Task<Page<TechnicalSourceInfo>> SourcesAsync(bool repositories, int offset, CancellationToken token);
    Task<Page<TechnicalNode>> ObjectsAsync(Guid sourceId, string? search, string? scope, int offset, CancellationToken token);
    Task<TechnicalDefinition?> DefinitionAsync(string id, Guid versionId, int offset, int metadataOffset, CancellationToken token);
    Task<Page<TechnicalVersion>> VersionsAsync(string id, int offset, CancellationToken token);
    Task<TechnicalComparison?> CompareAsync(string id, Guid before, string otherId, Guid after, int offset, CancellationToken token);
    Task<TechnicalGraph> GraphAsync(string id, Guid? versionId, bool reverse, string? environment, string? kind, Resolution? resolution, int offset, CancellationToken token);
    Task<TechnicalRequest?> RequestAsync(string id, int offset, CancellationToken token);
}
