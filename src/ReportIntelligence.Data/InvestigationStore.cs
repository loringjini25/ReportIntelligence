using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Application;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

public sealed class InvestigationStore(WorkspaceDb db, TimeProvider clock, WorkspaceMode mode, WorkspaceGrants grants)
    : IInvestigationReader, IReviewWorkflow
{
    public async Task<Page<RequestSummary>> ListAsync(int offset, int limit, CancellationToken cancellationToken)
    {
        var visible = grants.VisibleQueue(mode);
        if (visible is null)
        {
            return new([], null);
        }

        var rows = await visible.AsNoTracking().OrderBy(x => x.Priority).ThenBy(x => x.Id)
            .Skip(offset).Take(limit + 1)
            .Select(x => new RequestSummary(x.Id, x.Title, x.ReportId, x.Priority, x.Status,
                db.TeamsRequestDetails.Any(t => t.InvestigationId == x.Id)))
            .ToListAsync(cancellationToken);
        IEnumerable<RequestSummary> result = rows.Take(limit);
        if (!mode.Synthetic && rows.Count != 0)
        {
            var scope = await grants.ReportIdsAsync(cancellationToken);
            result = result.Select(row => scope.Contains(row.ReportId) ? row : row with { ReportId = "" });
        }
        return new(result.ToArray(), ReadWorkspace.NextOffset(offset, limit, rows.Count));
    }

    public async Task<Investigation?> FindAsync(string id, CancellationToken cancellationToken)
    {
        var visible = grants.VisibleInvestigations(mode);
        var row = visible is null ? null : await visible.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (row is null)
        {
            return null;
        }

        var history = await db.Reviews.AsNoTracking()
            .Where(x => x.InvestigationId == id && x.Version <= row.Version)
            .OrderByDescending(x => x.Version).Take(ReadWorkspace.PageLimit)
            .Select(x => new ReviewEvent(x.Version, x.Status, x.Actor, x.At)).ToListAsync(cancellationToken);
        var outdated = await db.TeamsRequestDetails.AnyAsync(x => x.InvestigationId == id && x.InvestigationOutdated, cancellationToken);
        return new(new(row.Id, row.Title, row.ReportId, row.Priority, row.Status), row.OriginalMessage,
            row.Finding, row.Before, row.Proposed, row.Validation, row.Risk, row.Version, history, outdated || row.SourceOutdated);
    }

    public async Task<ReviewOutcome> RecordAsync(
        string id, int version, ReviewDecision decision, string actor, CancellationToken cancellationToken)
    {
        if (id is not { Length: > 0 and <= 64 } || actor is not { Length: > 0 and <= 128 }
            || !Enum.IsDefined(decision))
        {
            return ReviewOutcome.Conflict;
        }

        var visible = grants.VisibleInvestigations(mode);
        var row = visible is null ? null : await visible.AsTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (row is null)
        {
            return ReviewOutcome.Missing;
        }

        if (row.Version != version || row.Status != ReviewStatus.Pending || row.Proposed is null || row.SourceOutdated
            || await db.TeamsRequestDetails.AnyAsync(x => x.InvestigationId == id && x.InvestigationOutdated, cancellationToken))
        {
            return ReviewOutcome.Conflict;
        }

        row.Status = decision switch
        {
            ReviewDecision.Approve => ReviewStatus.Approved,
            ReviewDecision.Reject => ReviewStatus.Rejected,
            ReviewDecision.RequestRevision => ReviewStatus.RevisionRequested,
            _ => throw new ArgumentOutOfRangeException(nameof(decision))
        };
        row.Version++;
        db.Reviews.Add(new()
        {
            InvestigationId = id, Version = row.Version, Actor = actor, At = clock.GetUtcNow(), Status = row.Status
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return ReviewOutcome.Recorded;
        }
        catch (DbUpdateConcurrencyException)
        {
            return ReviewOutcome.Conflict;
        }
    }
}
