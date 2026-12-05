using System.Text.Json;
using ReportIntelligence.Application;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

public sealed record DemonstrationCatalog(IReadOnlyList<ReportInspection> Reports);

public sealed class RegisteredReportCatalog(DemonstrationCatalog demo, WorkspaceDb db, IWorkspaceIdentity identity, WorkspaceMode mode) : IReportCatalog
{
    public IReadOnlyList<ReportInspection> Reports
    {
        get
        {
            var subject = identity.Subject ?? (mode.Synthetic ? new WorkspaceSubject(Guid.Empty, Guid.Empty) : null);
            if (subject is null) return [];
            var grants = db.ResourceGrants.Where(x => x.TenantId == subject.TenantId && x.ObjectId == subject.ObjectId).ToArray();
            bool Can(WorkspaceResourceKind kind, string id) => mode.Synthetic || grants.Any(x => x.Kind == kind && x.ResourceId == id);
            var sourceRows = db.ReportSources.Where(x => x.TenantId == subject.TenantId
                && db.ReportSourceGrants.Any(g => g.SourceId == x.Id && g.TenantId == subject.TenantId && g.ObjectId == subject.ObjectId)).ToArray();
            var sources = sourceRows.Select(x => x.Id).ToArray();
            var result = new List<ReportInspection>(mode.Synthetic ? demo.Reports : []);
            foreach (var report in db.RegisteredReports.Where(x => x.TenantId == subject.TenantId && sources.Contains(x.SourceId)).ToArray())
            {
                if (!Can(WorkspaceResourceKind.Report, report.Id)) continue;
                var snapshot = report.CurrentSnapshotId is { } id && Can(WorkspaceResourceKind.Snapshot, id.ToString("N"))
                    ? db.ReportSnapshots.Find(id) : null;
                var parsed = snapshot is null ? null : JsonSerializer.Deserialize<InspectionResult>(snapshot.EvidenceJson);
                var evidence = parsed?.Components.Where(x => Can(WorkspaceResourceKind.Component, x.Id))
                    .Where(x => x.Kind is not ("Report" or "ReportExtensions" or "Definition" or "Tmdl" or "Layout"))
                    .Take(500).Select(x => new Evidence(x.Kind, x.Name, x.Definition[..Math.Min(x.Definition.Length, 320)])).ToArray() ?? [];
                var source = sourceRows.Single(x => x.Id == report.SourceId);
                var metadata = JsonSerializer.Deserialize<string[]>(report.AliasesJson)!.Select(x => new Evidence("Alias", x, "Registered alias"))
                    .Concat(JsonSerializer.Deserialize<string[]>(source.ConversationsJson)!.Select(x => new Evidence("Conversation", x, "Registered conversation association")))
                    .Concat(string.IsNullOrEmpty(source.BusinessArea) ? [] : new[] { new Evidence("Business area", source.BusinessArea, "Registered business area") });
                result.Add(new(new(report.Id, report.Name, report.Format, snapshot is null ? "Not inspected or snapshot unavailable" : "Actual registered source inspection"),
                    evidence.Concat(metadata).ToArray(), parsed?.Limitations.Take(20).ToArray() ?? ["No authorized inspection snapshot."]));
            }
            return result.OrderBy(x => x.Report.Name, StringComparer.Ordinal).ToArray();
        }
    }
}
