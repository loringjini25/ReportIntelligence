using ReportIntelligence.Application;
using ReportIntelligence.Core;

namespace ReportIntelligence.Infrastructure;

public sealed class ReportCatalog(IEnumerable<ReportInspection> reports) : IReportCatalog
{
    public IReadOnlyList<ReportInspection> Reports { get; } =
        reports.OrderBy(x => x.Report.Name, StringComparer.Ordinal).ThenBy(x => x.Report.Id, StringComparer.Ordinal).ToArray();
}