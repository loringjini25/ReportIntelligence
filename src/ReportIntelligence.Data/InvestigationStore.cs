using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Application;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

public sealed class InvestigationStore(WorkspaceDb db, TimeProvider clock, WorkspaceMode mode, WorkspaceGrants grants)
    : IInvestigationReader, IReviewWorkflow
{
    public async Task<Page<RequestSummary>> ListAsync(int offset, int limit, CancellationToken cancellationToken)
    {
        var visible = grants.VisibleInvestigations(mode);
        if (visible is null)
        {
            return new([], null);
        }

        var rows = await visible.AsNoTracking().OrderBy(x => x.Priority).ThenBy(x => x.Id)
            .Skip(offset).Take(limit + 1)
            .Select(x => new RequestSummary(x.Id, x.Title, x.ReportId, x.Priority, x.Status))
            .ToListAsync(cancellationToken);
        return new(rows.Take(limit).ToArray(), ReadWorkspace.NextOffset(offset, limit, rows.Count));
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
        return new(new(row.Id, row.Title, row.ReportId, row.Priority, row.Status), row.OriginalMessage,
            row.Finding, row.Before, row.Proposed, row.Validation, row.Risk, row.Version, history);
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

        if (row.Version != version || row.Status != ReviewStatus.Pending || row.Proposed is null)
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