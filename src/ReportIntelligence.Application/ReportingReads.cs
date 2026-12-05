using ReportIntelligence.Core;

namespace ReportIntelligence.Application;

public interface IReportingRead
{
    Task<Page<RegisteredReport>> SearchAsync(string? query, int offset, int limit, CancellationToken token);
    Task<InspectionOverview?> OverviewAsync(string reportId, Guid? snapshotId, CancellationToken token);
    Task<Page<ReportComponent>> ComponentsAsync(string reportId, Guid snapshotId, string? kind, string? search, int offset, int limit, CancellationToken token);
    Task<string?> CodeAsync(string reportId, Guid snapshotId, string componentId, int offset, CancellationToken token);
    Task<Page<SnapshotInfo>> VersionsAsync(string reportId, int offset, int limit, CancellationToken token);
    Task<SnapshotComparison?> CompareAsync(string reportId, Guid before, string otherReportId, Guid after, int offset, int limit, CancellationToken token);
    Task<Page<ReportDependency>> DependenciesAsync(string reportId, Guid snapshotId, int offset, int limit, CancellationToken token);
    Task<Page<InspectionFinding>> FindingsAsync(string reportId, Guid snapshotId, int offset, int limit, CancellationToken token);
    Task<Page<RequestComponentEvidence>> RequestEvidenceAsync(string requestId, int offset, int limit, CancellationToken token);
}
