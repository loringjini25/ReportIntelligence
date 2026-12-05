using ReportIntelligence.Core;

namespace ReportIntelligence.Application;

public interface IReportCatalog
{
    IReadOnlyList<ReportInspection> Reports { get; }
}

public interface IInvestigationReader
{
    Task<Page<RequestSummary>> ListAsync(int offset, int limit, CancellationToken cancellationToken);
    Task<Investigation?> FindAsync(string id, CancellationToken cancellationToken);
}

public interface IReviewWorkflow
{
    Task<ReviewOutcome> RecordAsync(
        string id, int version, ReviewDecision decision, string actor, CancellationToken cancellationToken);
}

public enum ReviewOutcome { Recorded, Missing, Conflict }

public sealed record WorkspaceMode(bool Synthetic)
{
    public SystemStatus Status => new(
        Synthetic ? "Synthetic demo" : "Registered reporting workspace", "Read-only", false, Enum.GetNames<ReportFormat>());
}

public sealed class ReadWorkspace(
    IReportCatalog catalog, IInvestigationReader investigations, WorkspaceMode mode, IReportAccess access)
{
    public const int PageLimit = 20;
    public const int MaxOffset = 10_000;
    public SystemStatus Status => mode.Status;

    public async Task<Page<ReportSummary>> ReportsAsync(int offset, int limit, CancellationToken cancellationToken)
    {
        offset = BoundOffset(offset);
        limit = BoundLimit(limit);

        IEnumerable<ReportInspection> visible = catalog.Reports;
        if (!mode.Synthetic && catalog.Reports.Count > 0)
        {
            var ids = await access.ReportIdsAsync(cancellationToken);
            visible = visible.Where(item => ids.Contains(item.Report.Id));
        }

        var reports = visible.Skip(offset).Take(limit + 1).Select(x => x.Report).ToArray();
        return new(reports.Take(limit).ToArray(), NextOffset(offset, limit, reports.Length));
    }

    public async Task<ReportInspection?> ReportAsync(string id, CancellationToken cancellationToken)
    {
        var report = ValidId(id) ? catalog.Reports.FirstOrDefault(x => x.Report.Id == id) : null;
        return report is not null && (mode.Synthetic || await access.CanReadReportAsync(id, cancellationToken))
            ? report with { Evidence = report.Evidence.Take(24).ToArray(), Limitations = report.Limitations.Take(20).ToArray() } : null;
    }

    public Task<Page<RequestSummary>> RequestsAsync(int offset, int limit, CancellationToken cancellationToken) =>
        investigations.ListAsync(BoundOffset(offset), BoundLimit(limit), cancellationToken);

    public Task<Investigation?> InvestigationAsync(string id, CancellationToken cancellationToken) =>
        ValidId(id) ? investigations.FindAsync(id, cancellationToken) : Task.FromResult<Investigation?>(null);

    private static bool ValidId(string id) => id is { Length: > 0 and <= 64 };
    private static int BoundOffset(int offset) => Math.Clamp(offset, 0, MaxOffset);
    private static int BoundLimit(int limit) => Math.Clamp(limit, 1, PageLimit);

    public static int? NextOffset(int offset, int limit, int count) =>
        count > limit && offset + limit <= MaxOffset ? offset + limit : null;
}
