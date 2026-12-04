using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ReportIntelligence.Application;

namespace ReportIntelligence.Data;

public sealed record TeamsSyncResult(string State, int Messages = 0, int Requests = 0, string? Error = null);

public sealed class TeamsSync(WorkspaceDb db, TeamsConversationAccess access, TeamsGraphAccess credentials,
    ITeamsGraph graph, RequestIntake intake, TimeProvider clock, ILogger<TeamsSync> log)
{
    public Task<List<Guid>> DueAsync(CancellationToken token)
    {
        var now = clock.GetUtcNow();
        return db.TeamsConversations.Where(c => c.Enabled && c.Scheduled && c.NextDue <= now
                && (c.LeaseUntil == null || c.LeaseUntil <= now) && (c.RetryNotBefore == null || c.RetryNotBefore <= now)
                && db.TeamsConnections.Any(x => x.Id == c.ConnectionId && x.Connected))
            .OrderBy(x => x.NextDue).ThenBy(x => x.Id).Select(x => x.Id).Take(10).ToListAsync(token);
    }

    public Task<TeamsSyncResult> ManualAsync(Guid id, CancellationToken token) => RunAsync(id, false, token);
    public Task<TeamsSyncResult> ScheduledAsync(Guid id, CancellationToken token) => RunAsync(id, true, token);

    private async Task<TeamsSyncResult> RunAsync(Guid id, bool scheduled, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var query = scheduled ? db.TeamsConversations.Where(x => x.Scheduled && x.NextDue <= now) : access.Managed();
        var row = await query.SingleOrDefaultAsync(x => x.Id == id && x.Enabled
            && db.TeamsConnections.Any(c => c.Id == x.ConnectionId && c.Connected), token);
        if (row is null)
        {
            if (!scheduled) log.LogWarning("Teams manual sync denied or unavailable");
            return new("Unavailable");
        }
        if (row.LeaseUntil > now) return new("Busy");
        if (row.RetryNotBefore > now) return new("Throttled");
        if (row.LeaseRunId is { } previous)
        {
            var orphan = await db.SynchronizationRuns.FindAsync([previous], token);
            if (orphan is { State: "Running" })
            {
                orphan.State = "Interrupted";
                orphan.Completed = now;
            }
        }
        var run = new TeamsSyncRun { ConversationId = id, Started = now };
        row.LeaseUntil = now.AddMinutes(3);
        row.LeaseRunId = run.Id;
        row.Revision++;
        db.SynchronizationRuns.Add(run);
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException) { return new("Busy"); }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            var ct = deadline.Token;
            var connection = await db.TeamsConnections.FindAsync([row.ConnectionId], ct)
                ?? throw new TeamsGraphException("Disconnected");
            var checkpoint = await db.SynchronizationCheckpoints.FindAsync([id], ct);
            var history = now.AddDays(-row.HistoryDays);
            var batch = await graph.ReadAsync(row.Source(), await credentials.TokenAsync(connection, ct), history, checkpoint?.Watermark, ct);
            var messages = await SaveMessages(row, batch, history, ct);
            var requests = await intake.ClassifyAsync(row, messages, ct);
            if (checkpoint is null)
            {
                checkpoint = new() { ConversationId = id };
                db.SynchronizationCheckpoints.Add(checkpoint);
            }
            if (batch.Watermark > checkpoint.Watermark) checkpoint.Watermark = batch.Watermark;
            checkpoint.LastSuccess = clock.GetUtcNow();
            Complete(row, run, "Succeeded", null);
            row.RetryNotBefore = null;
            run.Messages = batch.Messages.Count;
            run.Requests = requests;
            await db.SaveChangesAsync(ct);
            log.LogInformation("Teams synchronization {Run} completed with {MessageCount} messages and {RequestCount} requests",
                run.Id, run.Messages, run.Requests);
            return new(run.State, run.Messages, run.Requests);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var reason = ex switch
            {
                TeamsGraphException known => known.Message,
                OperationCanceledException when token.IsCancellationRequested => "Canceled",
                OperationCanceledException => "TimedOut",
                HttpRequestException => "GraphUnavailable",
                DbUpdateConcurrencyException => "ConcurrentChange",
                _ => "SyncFailed"
            };
            return await FailAsync(id, run.Id, reason, (ex as TeamsGraphException)?.RetryAfter, token.IsCancellationRequested);
        }
    }

    private async Task<TeamsSyncResult> FailAsync(Guid id, Guid runId, string reason, TimeSpan? retryAfter, bool canceled)
    {
        db.ChangeTracker.Clear();
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var row = await db.TeamsConversations.FindAsync([id], cleanup.Token);
            var run = await db.SynchronizationRuns.FindAsync([runId], cleanup.Token);
            if (row?.LeaseRunId == runId && run is { State: "Running" })
            {
                Complete(row, run, canceled ? "Canceled" : "Failed", reason);
                if (retryAfter is { } delay && delay > TimeSpan.Zero)
                {
                    var now = clock.GetUtcNow();
                    row.RetryNotBefore = delay > DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + delay;
                }
                await db.SaveChangesAsync(cleanup.Token);
            }
        }
        catch (Exception ex) when (ex is DbUpdateException or OperationCanceledException)
        {
            log.LogWarning("Teams run {Run} cleanup deferred to lease recovery", runId);
        }
        log.LogWarning("Teams run {Run} ended with {Reason}", runId, reason);
        return new(canceled ? "Canceled" : "Failed", Error: reason);
    }

    private void Complete(TeamsConversation row, TeamsSyncRun run, string state, string? reason)
    {
        run.State = state;
        run.Error = reason;
        run.Completed = clock.GetUtcNow();
        row.NextDue = row.Scheduled ? run.Completed.Value.AddMinutes(row.IntervalMinutes) : null;
        row.LeaseRunId = null;
        row.LeaseUntil = null;
        row.Revision++;
    }

    private async Task<List<TeamsMessage>> SaveMessages(TeamsConversation row, TeamsBatch batch, DateTimeOffset history, CancellationToken token)
    {
        var incoming = batch.Messages.DistinctBy(x => x.Key).Where(x => x.Created >= history || x.Deleted is not null).ToArray();
        var keys = incoming.Select(x => x.Key).ToArray();
        var stored = await db.TeamsMessages.Where(x => x.ConversationId == row.Id && keys.Contains(x.SourceKey))
            .ToDictionaryAsync(x => x.SourceKey, token);
        var changed = new List<TeamsMessage>();
        foreach (var source in incoming.OrderBy(x => x.ParentId is not null).ThenBy(x => x.Created))
        {
            if (!stored.TryGetValue(source.Key, out var item))
            {
                item = new() { ConversationId = row.Id, SourceKey = source.Key, ExternalId = source.ExternalId,
                    ParentId = source.ParentId, Created = source.Created };
                db.TeamsMessages.Add(item);
            }
            else if (source.Modified < item.Modified || (item.Deleted is not null && source.Deleted is null)
                || source.Modified == item.Modified && source.Deleted == item.Deleted && source.Text == item.Text
                    && source.Author == item.Author && source.WebUrl == item.WebUrl)
            {
                continue;
            }

            item.Author = source.Author;
            item.Text = source.Deleted is null ? source.Text : "";
            item.Modified = source.Modified;
            item.Deleted = source.Deleted;
            item.WebUrl = source.WebUrl;
            item.Version++;
            db.TeamsMessageVersions.Add(new() { MessageId = item.Id, Version = item.Version, Modified = item.Modified,
                Deleted = item.Deleted is not null, Text = item.Text, Author = item.Author });
            if (item.Deleted is null)
                db.TeamsMessageAttachments.AddRange(source.Attachments.Take(13).Select(x => new TeamsMessageAttachment
                {
                    MessageId = item.Id, Version = item.Version, ExternalId = x.ExternalId, Name = x.Name, ContentType = x.ContentType, Hosted = x.Hosted
                }));
            changed.Add(item);
        }
        return changed;
    }
}