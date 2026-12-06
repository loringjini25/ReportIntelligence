using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Application;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

public sealed partial class DeveloperWorkspace
{
    private sealed record WorkData(DeveloperRequest[] Requests, AiRunInfo[] Runs, DeveloperTask[] Tasks, DeveloperEventRow[] Events,
        bool Limited);
    private const int ScanLimit = 100;

    public async Task<DeveloperOverview> OverviewAsync(DeveloperFilter filter, string? zone, CancellationToken token)
    {
        var data = await GatherAsync(filter, token);
        var selectedZone = Zone(zone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), selectedZone).DateTime);
        var from = filter.From ?? today;
        var through = filter.To ?? from;
        var periodRequests = data.Requests.Where(x => (filter.From is null && filter.To is null) || x.Reported is { } stamp &&
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(stamp, selectedZone).DateTime) is var date && date >= from && date <= through);
        var ids = periodRequests.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        return new(Slice(periodRequests, filter.Offset), Slice(Sort(data.Tasks.Where(x => ids.Contains(x.RequestId)), filter.Group), filter.Offset),
            Summarize(data, from, through, selectedZone.Id));
    }

    public async Task<Page<DeveloperTask>> TasksAsync(DeveloperFilter filter, CancellationToken token) =>
        Slice(Sort((await GatherAsync(filter, token)).Tasks, filter.Group), filter.Offset);

    public async Task<DeveloperSummary> SummaryAsync(DateOnly? from, DateOnly? through, string? zone, bool weekly, CancellationToken token)
    {
        var timeZone = Zone(zone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), timeZone).DateTime);
        var first = from ?? (weekly ? today.AddDays(-(((int)today.DayOfWeek + 6) % 7)) : today);
        var last = through ?? (weekly ? first.AddDays(6) : first);
        if (last < first || last.DayNumber - first.DayNumber > 92) throw new ArgumentException("Select an interval of up to 93 days.");
        return Summarize(await GatherAsync(new(), token), first, last, timeZone.Id);
    }

    private async Task<WorkData> GatherAsync(DeveloperFilter filter, CancellationToken token)
    {
        var authorized = grants.VisibleQueue(mode);
        if (Subject is null || authorized is null) return new([], [], [], [], false);
        var catalogItems = catalog.Reports.ToDictionary(x => x.Report.Id, x => x.Report, StringComparer.Ordinal);
        var allowed = authorized.AsNoTracking();
        if (filter.Priority is { } priority) allowed = allowed.Where(x => x.Priority == priority);
        var enlisted = await allowed.Select(x => new { x.Id, x.ReportId, x.Title, x.Priority, x.Status,
                Reported = db.TeamsRequestDetails.Where(t => t.InvestigationId == x.Id).Select(t => (DateTimeOffset?)t.Reported).FirstOrDefault() })
            .OrderByDescending(x => x.Reported).ThenBy(x => x.Priority).ThenBy(x => x.Id).Take(ScanLimit + 1).ToListAsync(token);
        var visible = new List<DeveloperRequest>();
        foreach (var item in enlisted.Take(ScanLimit))
        {
            var intake = await teams.RequestAsync(item.Id, token);
            var hasRequest = await requests.FindAsync(item.Id, token) is not null;
            if (!hasRequest && intake is null) continue;
            var reportId = catalogItems.ContainsKey(item.ReportId) ? item.ReportId : "";
            var report = catalogItems.GetValueOrDefault(reportId);
            var metadata = reportId.Length == 0 ? null : (await reports.OverviewAsync(reportId, null, token))?.Report;
            if (filter.Format is { } format && report?.Format != format || !Matches(report?.Name, filter.Report) ||
                !Matches(metadata?.BusinessArea, filter.BusinessArea) || !Matches(metadata?.Environment, filter.Environment) ||
                !Matches(intake?.Requester, filter.Requester) || filter.Conversation is { } conversation && intake?.ConversationId != conversation) continue;
            var state = intake?.Status switch { IntakeStatus.NeedsClarification => "Requires clarification", IntakeStatus.New when report is null => "Awaiting classification",
                IntakeStatus.New or IntakeStatus.Confirmed => "Awaiting investigation", _ => item.Status == ReviewStatus.NeedsClarification ? "Requires clarification" : item.Status.ToString() };
            visible.Add(new(item.Id, Clean(item.Title, 160) ?? item.Id, reportId, report?.Name, report?.Format,
                item.Priority, intake?.Category.ToString(), state, intake?.Reported, metadata?.BusinessArea, metadata?.Environment,
                intake?.ConversationId, Clean(intake?.Requester, 120), metadata?.Developer));
        }
        var ids = visible.Select(x => x.Id).ToArray();
        var runRows = await ai.Visible.AsNoTracking().Where(x => ids.Contains(x.RequestId)).OrderByDescending(x => x.CreatedAt)
            .ThenBy(x => x.Id).Take(ScanLimit + 1).ToListAsync(token);
        var runIds = runRows.Select(x => x.Id).ToArray();
        var taskRows = (await db.DeveloperTasks.AsNoTracking().Where(x => runIds.Contains(x.RunId)).ToListAsync(token))
            .ToDictionary(x => (x.RunId, x.ChangeId));
        var runs = new List<AiRunInfo>();
        var tasks = new List<DeveloperTask>();
        foreach (var run in runRows.Take(ScanLimit))
        {
            var availability = await ai.AvailabilityAsync(run, token);
            if (availability == EvidenceAvailability.Revoked) continue;
            var info = run.Info(availability == EvidenceAvailability.Changed);
            if (filter.Investigation is { } state && state != info.State) continue;
            if (run.Recommendation is null || run.State is AiRunState.Queued or AiRunState.Running or AiRunState.Failed or AiRunState.Cancelled)
            { runs.Add(info); continue; }
            var recommendation = Unpack<InvestigationSummary>(run.Recommendation);
            var context = new Context(run, recommendation, run.Evidence is { } evidence ? Unpack<AiPacket>(evidence).Evidence : [], info.Outdated);
            if (!await AttachedEvidenceVisible(context, token)) continue;
            runs.Add(info);
            tasks.AddRange(recommendation.Changes.Select(x => TaskInfo(context, x, taskRows.GetValueOrDefault((run.Id, x.Id))))
                .Where(x => (filter.Status is null || x.Status == filter.Status) && Matches(x.Developer, filter.Developer)));
        }
        var permittedRuns = runs.Select(x => x.Id).ToArray();
        var events = await db.DeveloperEvents.AsNoTracking().Where(x => permittedRuns.Contains(x.RunId) &&
                (x.Kind == "review" || x.Kind == "validation" || x.Kind == "implementation"))
            .OrderByDescending(x => x.At).ThenByDescending(x => x.Sequence).Take(1001).ToListAsync(token);
        if (filter.Validation is { } validation)
        {
            var states = events.Where(x => x.Kind == "validation").Select(x => (x.RunId, x.TargetId, Result: Unpack<ValidationObservation>(x.Payload)))
                .DistinctBy(x => (x.RunId, x.TargetId, x.Result.CheckId)).ToArray();
            tasks = tasks.Where(x => states.Any(s => s.RunId == x.RunId && s.TargetId == x.ChangeId && s.Result.State == validation) ||
                validation == ValidationState.NotExecuted && !states.Any(s => s.RunId == x.RunId && s.TargetId == x.ChangeId)).ToList();
        }
        var taskRequests = tasks.Select(t => t.RequestId).ToHashSet(StringComparer.Ordinal);
        var runRequests = runs.Select(t => t.RequestId).ToHashSet(StringComparer.Ordinal);
        var open = visible.Where(x => (filter.Investigation is null || runRequests.Contains(x.Id)) &&
            (filter.Status is null && filter.Validation is null && filter.Developer is null || taskRequests.Contains(x.Id)));
        return new(open.Select(x => x with { State = RequestState(x, tasks, runs) }).ToArray(), runs.ToArray(), tasks.ToArray(), events.Take(1000).ToArray(),
            enlisted.Count > ScanLimit || runRows.Count > ScanLimit || events.Count > 1000);
    }

    private static string RequestState(DeveloperRequest request, List<DeveloperTask> tasks, List<AiRunInfo> runs)
    {
        var proposalStates = tasks.Where(x => x.RequestId == request.Id).Select(x => x.Status).ToArray();
        if (proposalStates.Contains(WorkStatus.Closed) && proposalStates.All(x => x is WorkStatus.Closed or WorkStatus.Rejected or
                WorkStatus.Duplicate or WorkStatus.Superseded or WorkStatus.Cancelled)) return "Closed";
        if (proposalStates.Contains(WorkStatus.AwaitingImplementation) && proposalStates.Any(x => x is WorkStatus.Rejected or WorkStatus.PendingReview))
            return "Partially approved";
        if (proposalStates.FirstOrDefault() is var state && proposalStates.Length > 0) return state.ToString();
        return runs.FirstOrDefault(x => x.RequestId == request.Id)?.State.ToString() ?? request.State;
    }

    private static DeveloperSummary Summarize(WorkData data, DateOnly from, DateOnly through, string timeZone)
    {
        var zone = Zone(timeZone);
        bool InPeriod(DateTimeOffset? value)
        {
            if (value is null) return false;
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(value.Value, zone).DateTime);
            return date >= from && date <= through;
        }
        var incoming = data.Requests.Where(x => InPeriod(x.Reported)).ToArray();
        var permitted = data.Tasks.Select(x => (x.RunId, x.ChangeId)).ToHashSet();
        var closed = data.Tasks.Where(x => x.Status == WorkStatus.Closed).GroupBy(x => x.RequestId).Where(group =>
            !data.Tasks.Any(t => t.RequestId == group.Key && t.Status is not (WorkStatus.Closed or WorkStatus.Rejected or WorkStatus.Superseded or
                WorkStatus.Cancelled or WorkStatus.Duplicate))).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        var transitions = data.Events.Where(x => x.Kind == "review" && permitted.Contains((x.RunId, x.TargetId)) && InPeriod(x.At))
            .Select(x => (x.RunId, Entry: Unpack<ReviewEntry>(x.Payload))).ToArray();
        var runRequests = data.Runs.ToDictionary(x => x.Id, x => x.RequestId);
        var closedInvestigation = data.Events.Where(x => x.Kind == "review" && x.TargetId == "investigation")
            .DistinctBy(x => x.RunId).Where(x => Unpack<ReviewEntry>(x.Payload).Current == nameof(WorkStatus.Closed)).ToArray();
        closed.UnionWith(closedInvestigation.Select(x => runRequests[x.RunId]));
        int Status(WorkStatus state) => data.Tasks.Count(x => x.Status == state);
        var counts = new Dictionary<string, int>
        {
            ["New requests"] = incoming.Length,
            ["New bugs"] = incoming.Count(x => x.Category is "ReportedBug" or "IncorrectCalculation" or "DaxIssue" or "SqlIssue" or "SsrsExpressionIssue"),
            ["New business rule requests"] = incoming.Count(x => x.Category == "BusinessRuleChange"),
            ["Awaiting classification"] = data.Requests.Count(x => x.State == "Awaiting classification"),
            ["Requires clarification"] = data.Requests.Where(x => x.State == "Requires clarification").Select(x => x.Id)
                .Concat(data.Runs.Where(x => x.State == AiRunState.NeedsClarification).Select(x => x.RequestId))
                .Concat(data.Tasks.Where(x => x.Status == WorkStatus.Clarification).Select(x => x.RequestId)).Distinct().Count(),
            ["Awaiting investigation"] = data.Requests.Count(x => x.State == "Awaiting investigation" && data.Runs.All(r => r.RequestId != x.Id)),
            ["Queued investigations"] = data.Runs.Count(x => x.State == AiRunState.Queued),
            ["Running investigations"] = data.Runs.Count(x => x.State == AiRunState.Running),
            ["Completed investigations"] = data.Runs.Count(x => x.CompletedAt.HasValue && x.State is not (AiRunState.Cancelled or AiRunState.Failed) && InPeriod(x.CompletedAt)),
            ["Pending change reviews"] = Status(WorkStatus.PendingReview),
            ["Approved changes"] = transitions.Count(x => x.Entry.Decision == nameof(WorkAction.Approve)),
            ["Rejected changes"] = transitions.Count(x => x.Entry.Decision == nameof(WorkAction.Reject)),
            ["Awaiting manual implementation"] = Status(WorkStatus.AwaitingImplementation),
            ["Implemented changes"] = data.Events.Where(x => x.Kind == "implementation" && InPeriod(x.At) && permitted.Contains((x.RunId, x.TargetId)))
                .Select(x => (x.RunId, x.TargetId)).Distinct().Count(),
            ["Awaiting validation"] = Status(WorkStatus.AwaitingValidation),
            ["Completed validations"] = transitions.Count(x => x.Entry.Current == nameof(WorkStatus.Validated) && x.Entry.Previous != x.Entry.Current),
            ["Failed validations"] = Status(WorkStatus.ValidationFailed),
            ["Outdated recommendations"] = data.Tasks.Count(x => x.Stale),
            ["Closed requests"] = closed.Count,
            ["Requests resolved in period"] = transitions.Where(x => x.Entry.Current == nameof(WorkStatus.Closed))
                .Select(x => runRequests[x.RunId]).Where(closed.Contains).Concat(closedInvestigation.Where(x => InPeriod(x.At))
                    .Select(x => runRequests[x.RunId])).Distinct().Count(),
            ["Open requests"] = data.Requests.Length - closed.Count,
            ["External modifications applied automatically"] = 0
        };
        return new(from, through, zone.Id, counts, Sort(data.Tasks.Where(x => x.Status is WorkStatus.PendingReview or WorkStatus.AwaitingImplementation or
                WorkStatus.AwaitingValidation or WorkStatus.Reopened or WorkStatus.ValidationFailed), null)
            .Where(x => (x.ConfirmedPriority ?? x.SuggestedPriority) <= WorkPriority.High).Take(10).ToArray(),
            Trend(incoming.Select(x => x.Report)), Trend(incoming.Select(x => x.Category)),
            Trend(data.Tasks.Where(x => x.Language is "sql" or "plsql").Select(x => x.Component)), data.Limited);
    }

    private static Dictionary<string,int> Trend(IEnumerable<string?> values) => values.OfType<string>().GroupBy(x => x, StringComparer.Ordinal)
        .OrderByDescending(x => x.Count()).ThenBy(x => x.Key).Take(10).ToDictionary(x => x.Key, x => x.Count());

    private static IEnumerable<DeveloperTask> Sort(IEnumerable<DeveloperTask> source, string? group)
    {
        var ordered = source.OrderBy(x => group switch
        {
            "report" => x.Report, "request" => x.RequestId, "developer" => x.Developer,
            "component" => x.Component, "priority" => (x.ConfirmedPriority ?? x.SuggestedPriority).ToString("D"), _ => ""
        }, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.ConfirmedPriority ?? x.SuggestedPriority).ThenBy(x => x.Order)
            .ThenBy(x => x.Language is "sql" or "plsql" ? 0 : 1).ThenBy(x => x.RequestId).ThenBy(x => x.ChangeId).ToArray();
        var lookup = ordered.ToDictionary(x => (x.RunId, x.ChangeId));
        var emitted = new HashSet<(Guid, string)>();
        foreach (var item in ordered)
        {
            foreach (var required in item.Prerequisites)
                if (lookup.TryGetValue((item.RunId, required), out var before) && emitted.Add((before.RunId, before.ChangeId))) yield return before;
            if (emitted.Add((item.RunId, item.ChangeId))) yield return item;
        }
    }

    private static bool Matches(string? candidate, string? filter) => string.IsNullOrWhiteSpace(filter) ||
        filter.Length <= 120 && candidate?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true;

    internal static TimeZoneInfo Zone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return TimeZoneInfo.FindSystemTimeZoneById("Europe/Tirane");
        if (id.Length > 80) throw new ArgumentException("Unknown reporting time zone.");
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new ArgumentException("Unknown reporting time zone.");
        }
    }

    public async Task<Page<ReviewEntry>> ReviewHistoryAsync(Guid run, int offset, CancellationToken token)
    {
        if (await LoadAsync(run, token) is null) return new([], null);
        offset = Math.Clamp(offset, 0, ReadWorkspace.MaxOffset);
        var entries = await db.DeveloperEvents.AsNoTracking().Where(x => x.RunId == run && x.Kind == "review")
            .OrderByDescending(x => x.Sequence).Skip(offset).Take(16).Select(x => x.Payload).ToListAsync(token);
        return new(entries.Take(15).Select(Unpack<ReviewEntry>).ToArray(), ReadWorkspace.NextOffset(offset, 15, entries.Count));
    }

    public async Task<Page<FeedbackEntry>> FeedbackAsync(Guid run, int offset, CancellationToken token)
    {
        if (await LoadAsync(run, token) is null) return new([], null);
        var entries = await db.DeveloperEvents.AsNoTracking().Where(x => x.RunId == run && x.Kind == "feedback")
            .OrderByDescending(x => x.Sequence).Take(100).Select(x => x.Payload).ToListAsync(token);
        var result = new List<FeedbackEntry>();
        foreach (var data in entries)
        {
            var entry = Unpack<FeedbackEntry>(data);
            if (!entry.Note.Rule.HasValue || await RuleInfo(entry.Note.Rule.Value, token) is not null) result.Add(entry);
        }
        return Slice(result, offset);
    }

    public async Task<bool> SaveFeedbackAsync(Guid run, FeedbackNote feedback, CancellationToken token)
    {
        if (Subject is not { } actor || !Enum.IsDefined(feedback.Kind) || string.IsNullOrWhiteSpace(feedback.Explanation) ||
            !Safe(feedback.Explanation, 1200) || !Safe(feedback.Corrected, 1200) || !Safe(feedback.Alternative, 1400) ||
            feedback.Evidence is not { Length: <= 12 } ||
            feedback.Rule.HasValue && await RuleInfo(feedback.Rule.Value, token) is null) return false;
        var context = await LoadAsync(run, token, true);
        if (context is null || feedback.Evidence.Any(x => !context.Evidence.Any(e => e.Id == x && e.Kind != EvidenceKind.ReviewerFeedback))) return false;
        var usage = await db.AiUsage.Where(x => x.RunId == run && x.Stage == AiStage.Recommendation && x.Status == "Succeeded")
            .OrderByDescending(x => x.At).Select(x => x.Model).FirstOrDefaultAsync(token);
        var now = clock.GetUtcNow();
        await Append(context.Run, "feedback", "investigation", now, _ =>
            new FeedbackEntry(run, context.Run.Version, context.Run.Provider, usage, actor.ObjectId.ToString("D"), now, feedback), token);
        return await Save(token);
    }

    public async Task<Page<RegressionDefinition>> RegressionAsync(string report, int offset, CancellationToken token)
    {
        if (Subject is not { } actor || !Id(report)) return new([], null);
        var graph = await reports.GraphSnapshotAsync(report, null, token);
        if (graph is null) return new([], null);
        var ids = graph.Value.Components.Select(x => x.Id).ToArray();
        offset = Math.Clamp(offset, 0, ReadWorkspace.MaxOffset);
        var rows = await db.RegressionDefinitions.AsNoTracking().Where(x => x.Tenant == actor.TenantId && x.ReportId == report &&
                (x.Component == null || ids.Contains(x.Component))).OrderByDescending(x => x.Created).ThenBy(x => x.Id)
            .Skip(offset).Take(16).ToListAsync(token);
        return new(rows.Take(15).Select(x => new RegressionDefinition(x.Id, x.ReportId, x.Component, Unpack<ValidationCheck>(x.Payload),
            x.Created)).ToArray(), ReadWorkspace.NextOffset(offset, 15, rows.Count));
    }

    public async Task<bool> RegisterRegressionAsync(string report, string? component, ValidationCheck check, CancellationToken token)
    {
        if (Subject is not { } actor || !ValidCheck(check) || !await ai.RuleScopeVisible(report, component, null, token)) return false;
        db.RegressionDefinitions.Add(new() { Tenant = actor.TenantId, ReportId = report, Component = component, Created = clock.GetUtcNow(),
            Payload = Pack(check with { Id = "", Evidence = [] }) });
        return await Save(token);
    }

    public async Task<bool> CopyCheckAsync(Guid run, string change, int revision, Guid? definition, Guid? predecessor,
        string? predecessorChange, string? checkId, CancellationToken token)
    {
        var context = await LoadAsync(run, token);
        if (context is null || Subject is not { } actor) return false;
        if (definition is { } id)
        {
            var template = await db.RegressionDefinitions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.Tenant == actor.TenantId &&
                x.ReportId == context.Run.ReportId, token);
            var target = context.Recommendation.Changes.SingleOrDefault(x => x.Id == change);
            var component = context.Evidence.FirstOrDefault(x => x.Id == target?.TargetEvidenceId)?.ResourceId;
            if (template is null || template.Component is not null && (template.Component != component ||
                !await ai.RuleScopeVisible(template.ReportId, template.Component, null, token))) return false;
            return await SaveCheckAsync(run, change, revision, Unpack<ValidationCheck>(template.Payload), token);
        }
        if (predecessor is { } previous && predecessorChange is not null && await ChangeAsync(previous, predecessorChange, token) is { } detail &&
            detail.Task.RequestId == context.Run.RequestId && detail.Plan.FirstOrDefault(x => x.Id == checkId) is { } check)
            return await SaveCheckAsync(run, change, revision, check, token);
        return false;
    }
}
