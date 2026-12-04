using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Application;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

public sealed class TeamsConversationAccess(WorkspaceDb db, WorkspaceMode mode, IWorkspaceIdentity identity)
{
    public static WorkspaceSubject DemoSubject { get; } = new(
        Guid.Parse("f97858be-d566-4a92-bec2-c3cbfeb00894"), Guid.Parse("1c10dfb3-31ad-45cf-a27c-81f6d1de7805"));

    internal WorkspaceSubject? Subject => mode.Synthetic ? DemoSubject : identity.Subject;

    internal IQueryable<TeamsConversation> Visible()
    {
        if (Subject is not { } owner) return db.TeamsConversations.Where(_ => false);
        return db.TeamsConversations.Where(c => db.ConversationResourceGrants.Any(g =>
            g.ConversationId == c.Id && g.TenantId == owner.TenantId && g.ObjectId == owner.ObjectId)
            && db.TeamsConnections.Any(a => a.Id == c.ConnectionId && a.TenantId == owner.TenantId));
    }

    internal IQueryable<TeamsConnection> OwnedConnections() => Subject is { } owner
        ? db.TeamsConnections.Where(x => x.OwnerId == owner.ObjectId && x.TenantId == owner.TenantId)
        : db.TeamsConnections.Where(_ => false);

    internal IQueryable<TeamsConversation> Managed() => Visible()
        .Where(c => OwnedConnections().Any(x => x.Id == c.ConnectionId));
}

public sealed class TeamsReads(WorkspaceDb db, TeamsConversationAccess access, IReportAccess reports,
    WorkspaceMode mode, IReportCatalog catalog) : ITeamsRead
{
    public Task<Page<TeamsConversationItem>> ConversationsAsync(int offset, int limit, CancellationToken token) =>
        PageAsync(ConversationItems().OrderBy(x => x.Name).ThenBy(x => x.Id), offset, limit, token);

    public async Task<TeamsContext?> ContextAsync(Guid conversation, TeamsFilters filters, int offset, int limit, CancellationToken token)
    {
        var item = await ConversationItems().SingleOrDefaultAsync(x => x.Id == conversation, token);
        return item is null ? null : new(item, await MessagesAsync(conversation, filters, offset, limit, token));
    }

    public async Task<Page<TeamsMessageItem>> MessagesAsync(Guid? conversation, TeamsFilters filters, int offset, int limit,
        CancellationToken token)
    {
        var query = VisibleMessages();
        if (conversation.HasValue) query = query.Where(x => x.ConversationId == conversation);
        if (Term(filters.Author) is { } author) query = query.Where(x => x.Author.ToUpper().Contains(author));
        if (Term(filters.Text) is { } text) query = query.Where(x => x.Deleted == null && x.Text.ToUpper().Contains(text));
        if (filters.From is { } start) query = query.Where(x => x.Created >= start);
        if (filters.To is { } end) query = query.Where(x => x.Created < end);
        if (filters.RequestId is { Length: > 0 and <= 64 } request)
            query = query.Where(x => db.ChangeRequestMessages.Any(m => m.MessageId == x.Id && m.InvestigationId == request));
        if (filters.Category is { } category)
            query = query.Where(x => db.RequestClassificationResults.Any(m => m.MessageId == x.Id && m.Category == category));
        if (filters.ReportId is { Length: > 0 and <= 64 } report)
        {
            if (!mode.Synthetic && !await reports.CanReadReportAsync(report, token)) return new([], null);
            query = query.Where(x => db.ChangeRequestMessages.Any(m => m.MessageId == x.Id &&
                db.Investigations.Any(i => i.Id == m.InvestigationId && i.ReportId == report)));
        }
        return await MessagePage(query, offset, limit, token);
    }

    public async Task<TeamsMessageDetail?> MessageAsync(Guid message, CancellationToken token)
    {
        var current = await VisibleMessages().SingleOrDefaultAsync(x => x.Id == message, token);
        if (current is null) return null;
        var versions = await db.TeamsMessageVersions.Where(x => x.MessageId == message).OrderByDescending(x => x.Version).Take(10)
            .Select(x => new TeamsMessageVersionItem(x.Version, x.Modified, x.Deleted, x.Text, x.Author)).ToListAsync(token);
        var files = await db.TeamsMessageAttachments.Where(x => x.MessageId == message && x.Version == current.Version)
            .OrderBy(x => x.Id).Take(12).Select(x => new TeamsAttachmentItem(x.Name, x.ContentType, x.Hosted ? x.Id : null)).ToListAsync(token);
        return new(new(current.Id, current.ConversationId, current.ExternalId, current.ParentId, current.Author, current.Created,
            current.Modified, current.Deleted != null, current.Text, current.WebUrl), versions, files);
    }

    public Task<Page<TeamsMessageItem>> RequestMessagesAsync(string request, int offset, int limit, CancellationToken token) =>
        MessagePage(VisibleMessages().Where(x => db.ChangeRequestMessages.Any(link => link.MessageId == x.Id
            && link.InvestigationId == request) && VisibleRequests().Any(r => r.InvestigationId == request && r.ConversationId == x.ConversationId)),
            offset, limit, token);

    public Task<Page<TeamsClarification>> ClarificationsAsync(string request, int offset, int limit, CancellationToken token) =>
        PageAsync(db.RequestClarifications.Where(x => x.InvestigationId == request &&
                VisibleRequests().Any(r => r.InvestigationId == x.InvestigationId) && VisibleMessages().Any(m => m.Id == x.MessageId))
            .OrderBy(x => x.Created).ThenBy(x => x.MessageId).ThenBy(x => x.MessageVersion)
            .Select(x => new TeamsClarification(x.MessageId, x.Created, x.Text, x.Conflict)), offset, limit, token);

    public async Task<Page<TeamsRequestItem>> RequestsAsync(string? report, int offset, int limit, CancellationToken token)
    {
        var query = VisibleRequests().Where(x => x.Intake != IntakeStatus.Merged && x.Intake != IntakeStatus.Rejected);
        if (report is not null)
        {
            if (!mode.Synthetic && !await reports.CanReadReportAsync(report, token)) return new([], null);
            query = query.Where(x => db.Investigations.Any(i => i.Id == x.InvestigationId && i.ReportId == report));
        }
        var page = await PageAsync(query.OrderBy(x => db.Investigations.Where(i => i.Id == x.InvestigationId)
            .Select(i => i.Priority).First()).ThenByDescending(x => x.Reported).ThenBy(x => x.InvestigationId), offset, limit, token);
        var scope = mode.Synthetic ? null : await reports.ReportIdsAsync(token);
        var items = new List<TeamsRequestItem>(page.Items.Count);
        foreach (var item in page.Items) items.Add(await RequestItem(item, scope, token));
        return new(items, page.NextOffset);
    }

    public async Task<TeamsRequestItem?> RequestAsync(string request, CancellationToken token)
    {
        var row = await VisibleRequests().FirstOrDefaultAsync(x => x.InvestigationId == request, token);
        return row is null ? null : await RequestItem(row, mode.Synthetic ? null : await reports.ReportIdsAsync(token), token);
    }

    public Task<Page<TeamsSyncItem>> RunsAsync(Guid? conversation, int offset, int limit, CancellationToken token) =>
        PageAsync(db.SynchronizationRuns.Where(x => (!conversation.HasValue || x.ConversationId == conversation)
            && access.Visible().Any(c => c.Id == x.ConversationId)).OrderByDescending(x => x.Started).ThenBy(x => x.Id)
            .Select(x => new TeamsSyncItem(x.ConversationId, x.Started, x.Completed, x.State, x.Messages, x.Requests, x.Error)),
            offset, limit, token);

    internal IQueryable<TeamsRequestMetadata> VisibleRequests() =>
        db.TeamsRequestDetails.Where(x => access.Visible().Any(c => c.Id == x.ConversationId));

    private IQueryable<TeamsMessage> VisibleMessages() =>
        db.TeamsMessages.Where(m => access.Visible().Any(c => c.Id == m.ConversationId));

    private IQueryable<TeamsConversationItem> ConversationItems() =>
        access.Visible().Select(x => new TeamsConversationItem(x.Id, x.Name, x.Kind, x.Enabled, x.Scheduled, x.HistoryDays,
            x.IntervalMinutes, db.SynchronizationCheckpoints.Where(p => p.ConversationId == x.Id)
                .Select(p => (DateTimeOffset?)p.LastSuccess).FirstOrDefault()));

    private async Task<TeamsRequestItem> RequestItem(TeamsRequestMetadata row, IReadOnlySet<string>? scope, CancellationToken token)
    {
        var source = await db.TeamsMessages.AsNoTracking().SingleAsync(x => x.Id == row.OriginMessageId, token);
        var request = await db.Investigations.AsNoTracking().SingleAsync(x => x.Id == row.InvestigationId, token);
        var classification = await db.RequestClassificationResults.AsNoTracking()
            .Where(x => x.InvestigationId == row.InvestigationId && x.MessageId == row.OriginMessageId)
            .OrderByDescending(x => x.Producer == "Human correction").ThenByDescending(x => x.ClassifiedAt)
            .ThenByDescending(x => x.MessageVersion).ThenByDescending(x => x.Id).FirstAsync(token);
        var candidates = Values<ReportCandidate>(row.CandidateJson).Where(x => scope is null || scope.Contains(x.Id)).ToArray();
        var reportId = request.ReportId.Length > 0 && (scope is null || scope.Contains(request.ReportId)) ? request.ReportId : null;
        var format = catalog.Reports.FirstOrDefault(x => x.Report.Id == reportId)?.Report.Format;
        var current = source.Deleted == null ? source.Text : "Source message deleted";
        var filters = RequestFields.Extract(current, "filter");
        var parameters = RequestFields.Extract(current, "parameter");
        return new(row.InvestigationId, source.Deleted == null ? request.Title : "Source message deleted", current,
            source.Author, row.ConversationId, row.Reported, row.LastClarification, reportId, format, classification.Category,
            classification.Confidence, classification.Producer, classification.Language, request.Priority, row.Intake, row.MissingInformation,
            row.InvestigationOutdated, current, row.ExpectedBehavior, filters, parameters, Values<string>(row.DatesJson),
            candidates, row.MergedInto, row.Version, row.ResolvedEffectiveDate, Values<string>(classification.EvidenceJson));
    }

    private static Task<Page<TeamsMessageItem>> MessagePage(IQueryable<TeamsMessage> query, int offset, int limit, CancellationToken token) =>
        PageAsync(query.OrderBy(x => x.Created).ThenBy(x => x.Id).Select(x => new TeamsMessageItem(x.Id, x.ConversationId,
            x.ExternalId, x.ParentId, x.Author, x.Created, x.Modified, x.Deleted != null, x.Text, x.WebUrl)), offset, limit, token);

    private static async Task<Page<T>> PageAsync<T>(IQueryable<T> query, int offset, int limit, CancellationToken token) where T : class
    {
        offset = Math.Clamp(offset, 0, ReadWorkspace.MaxOffset);
        limit = Math.Clamp(limit, 1, 10);
        var rows = await query.AsNoTracking().Skip(offset).Take(limit + 1).ToListAsync(token);
        return new(rows.Take(limit).ToArray(), ReadWorkspace.NextOffset(offset, limit, rows.Count));
    }

    internal static T[] Values<T>(string json) => JsonSerializer.Deserialize<T[]>(json) ?? [];
    private static string? Term(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(100, value.Trim().Length)].ToUpperInvariant();
}

internal static class RequestFields
{
    public static IReadOnlyList<string> Extract(string text, string label) =>
        text.Split(['.', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => x.Contains(label, StringComparison.OrdinalIgnoreCase)).Take(4)
            .Select(x => x[..Math.Min(180, x.Length)]).ToArray();

    public static string? Expected(string text) => text.Split(['.', '\n', ';'],
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .FirstOrDefault(x => x.Contains("should ", StringComparison.OrdinalIgnoreCase)
            || x.Contains("expected", StringComparison.OrdinalIgnoreCase) || x.Contains("duhet ", StringComparison.OrdinalIgnoreCase));
}