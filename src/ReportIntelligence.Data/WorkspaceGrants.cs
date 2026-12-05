using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Application;

namespace ReportIntelligence.Data;

public enum WorkspaceResourceKind
{
    Report = 1, Investigation = 2, Snapshot = 3, Component = 4,
    TechnicalSource = 5, TechnicalObject = 6, TechnicalVersion = 7
}

public sealed class WorkspaceResourceGrant
{
    public required Guid TenantId { get; init; }
    public required Guid ObjectId { get; init; }
    public required WorkspaceResourceKind Kind { get; init; }
    public required string ResourceId { get; init; }
}

public sealed class WorkspaceGrants(WorkspaceDb db, IWorkspaceIdentity identity, TeamsConversationAccess conversations) : IReportAccess
{
    public async Task<IReadOnlySet<string>> ReportIdsAsync(CancellationToken cancellationToken)
    {
        if (identity.Subject is not { } subject)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        var ids = await ResourceIds(subject, WorkspaceResourceKind.Report).ToListAsync(cancellationToken);
        return ids.ToHashSet(StringComparer.Ordinal);
    }

    public async Task<bool> CanReadReportAsync(string id, CancellationToken cancellationToken) =>
        identity.Subject is { } subject
        && await ResourceIds(subject, WorkspaceResourceKind.Report).AnyAsync(x => x == id, cancellationToken);

    internal IQueryable<InvestigationRow>? VisibleInvestigations(WorkspaceMode mode)
    {
        if (mode.Synthetic)
        {
            return db.Investigations.Where(i => !db.TeamsRequestDetails.Any(t => t.InvestigationId == i.Id
                && (t.Intake == IntakeStatus.Rejected || t.Intake == IntakeStatus.Merged)));
        }

        if (identity.Subject is not { } subject)
        {
            return null;
        }

        var visible = db.Investigations.Where(i => !db.TeamsRequestDetails.Any(t => t.InvestigationId == i.Id)
            || db.TeamsRequestDetails.Any(t => t.InvestigationId == i.Id && t.Intake != IntakeStatus.Rejected
                && t.Intake != IntakeStatus.Merged && conversations.Visible().Any(c => c.Id == t.ConversationId)));
        var requests = ResourceIds(subject, WorkspaceResourceKind.Investigation);
        var reports = ResourceIds(subject, WorkspaceResourceKind.Report);

        // Use the same case-sensitive comparison as the catalog even on a case-insensitive SQL Server database.
        if (db.Database.IsSqlServer())
        {
            const string ordinal = "Latin1_General_100_BIN2";
            return visible.Where(row =>
                requests.Contains(EF.Functions.Collate(row.Id, ordinal))
                && reports.Contains(EF.Functions.Collate(row.ReportId, ordinal)));
        }

        return visible.Where(row => requests.Contains(row.Id) && reports.Contains(row.ReportId));
    }

    internal IQueryable<InvestigationRow>? VisibleQueue(WorkspaceMode mode)
    {
        var investigations = VisibleInvestigations(mode);
        if (mode.Synthetic || investigations is null) return investigations;
        var selected = conversations.Visible();
        return db.Investigations.Where(i => investigations.Any(x => x.Id == i.Id)
            || db.TeamsRequestDetails.Any(x => x.InvestigationId == i.Id && x.Intake != IntakeStatus.Rejected
                && x.Intake != IntakeStatus.Merged && selected.Any(c => c.Id == x.ConversationId)));
    }

    private IQueryable<string> ResourceIds(WorkspaceSubject subject, WorkspaceResourceKind kind) =>
        db.ResourceGrants
            .Where(grant => grant.TenantId == subject.TenantId && grant.ObjectId == subject.ObjectId && grant.Kind == kind)
            .Select(grant => grant.ResourceId);
}
