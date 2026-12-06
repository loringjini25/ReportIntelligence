using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

public sealed record SummaryHistoryItem(Guid Id, bool Weekly, DateTimeOffset Generated, DeveloperSummary Summary);
public sealed record SummaryScheduleInfo(bool Weekly, bool Enabled, string Zone, TimeOnly Time, DateTimeOffset? Next);
public sealed record ExportSelection(string Kind, Guid? Run = null, string? Change = null, string? Report = null,
    Guid? Series = null, DateOnly? From = null, DateOnly? To = null, string? Zone = null, WorkStatus? Status = null);
public sealed record ExportDataset(string Title, object Content, string[] Lines, IReadOnlyDictionary<string, string[][]> Tables, string Digest);
public sealed record ExportDownload(Guid Id, string Format, byte[] Bytes);

public sealed partial class DeveloperWorkspace
{
    public async Task<IReadOnlyList<SummaryScheduleInfo>> SchedulesAsync(CancellationToken token)
    {
        if (Subject is not { } actor) return [];
        var rows = await db.SummarySchedules.AsNoTracking().Where(x => x.Tenant == actor.TenantId && x.Owner == actor.ObjectId).ToListAsync(token);
        return rows.Select(x => new SummaryScheduleInfo(x.Weekly, x.Enabled, x.Zone, x.Time, x.Next)).ToArray();
    }

    public async Task<bool> ScheduleAsync(bool weekly, bool enabled, string zone, TimeOnly time, CancellationToken token)
    {
        if (Subject is not { } actor) return false;
        var timeZone = Zone(zone);
        var row = await db.SummarySchedules.FindAsync([actor.TenantId, actor.ObjectId, weekly], token);
        if (row is null)
        {
            row = new() { Tenant = actor.TenantId, Owner = actor.ObjectId, Weekly = weekly, Zone = timeZone.Id, Time = time };
            db.SummarySchedules.Add(row);
        }
        row.Enabled = enabled;
        row.Zone = timeZone.Id;
        row.Time = time;
        row.Next = enabled ? NextSchedule(clock.GetUtcNow(), timeZone, time, weekly) : null;
        row.Lease = null;
        row.LeaseUntil = null;
        row.Revision++;
        return await Save(token);
    }

    public async Task<bool> ProcessSummaryAsync(AiWorkerIdentity workerIdentity, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var row = await db.SummarySchedules.Where(x => x.Enabled && x.Next <= now && (x.LeaseUntil == null || x.LeaseUntil < now))
            .OrderBy(x => x.Next).FirstOrDefaultAsync(token);
        if (row is null) return false;
        var lease = Guid.NewGuid();
        row.Lease = lease;
        row.LeaseUntil = now.AddMinutes(3);
        row.Revision++;
        if (!await Save(token)) return false;
        workerIdentity.Subject = new(row.Tenant, row.Owner);
        try
        {
            var zone = Zone(row.Zone);
            var localDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(row.Next!.Value, zone).DateTime);
            var from = localDay.AddDays(row.Weekly ? -7 : -1);
            var through = localDay.AddDays(-1);
            if (!await db.DeveloperSummaries.AnyAsync(x => x.Tenant == row.Tenant && x.Owner == row.Owner &&
                x.Weekly == row.Weekly && x.ScheduledDate == localDay, token))
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(90));
                var data = await GatherAsync(new(), deadline.Token);
                var summary = Summarize(data, from, through, zone.Id);
                var payload = Pack(summary);
                db.DeveloperSummaries.Add(new()
                {
                    Tenant = row.Tenant, Owner = row.Owner, At = now, ScheduledDate = localDay, Weekly = row.Weekly, Zone = row.Zone,
                    Digest = Hash(payload), Payload = payload, Resources = Pack(new SummaryResources(
                        data.Requests.Select(x => x.Id).ToArray(), data.Runs.Select(x => x.Id).ToArray()))
                });
            }
            row.Next = NextSchedule(now, zone, row.Time, row.Weekly);
            row.Lease = null;
            row.LeaseUntil = null;
            row.Revision++;
            return await Save(token);
        }
        finally { workerIdentity.Subject = null; }
    }

    private sealed record SummaryResources(string[] Requests, Guid[] Runs);
    public async Task<IReadOnlyList<SummaryHistoryItem>> SummaryHistoryAsync(CancellationToken token)
    {
        if (Subject is not { } actor) return [];
        var list = await db.DeveloperSummaries.AsNoTracking().Where(x => x.Tenant == actor.TenantId && x.Owner == actor.ObjectId)
            .OrderByDescending(x => x.At).Take(12).ToListAsync(token);
        var allowed = new List<SummaryHistoryItem>();
        var authorizations = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var item in list)
        {
            var resources = Unpack<SummaryResources>(item.Resources);
            var visible = true;
            foreach (var request in resources.Requests)
            {
                if (!authorizations.TryGetValue(request, out var access))
                    authorizations[request] = access = await requests.FindAsync(request, token) is not null || await teams.RequestAsync(request, token) is not null;
                if (!access) { visible = false; break; }
            }
            if (!visible) continue;
            foreach (var run in resources.Runs)
            {
                var original = await ai.ResultsAsync(run, token);
                if (original is null || original.Recommendation is not null && await LoadAsync(run, token) is null) { visible = false; break; }
            }
            if (visible && Hash(item.Payload) == item.Digest)
                allowed.Add(new(item.Id, item.Weekly, item.At, Unpack<DeveloperSummary>(item.Payload)));
        }
        return allowed;
    }

    internal static DateTimeOffset NextSchedule(DateTimeOffset now, TimeZoneInfo zone, TimeOnly time, bool weekly)
    {
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        if (weekly) date = date.AddDays((8 - (int)date.DayOfWeek) % 7);
        var result = Start(date);
        if (result > now) return result;
        return Start(date.AddDays(weekly ? 7 : 1));

        DateTimeOffset Start(DateOnly day)
        {
            var local = day.ToDateTime(time);
            while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
            return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
        }
    }

    public async Task<ExportDataset?> ExportDataAsync(ExportSelection selection, CancellationToken token)
    {
        if (Subject is not { } actor) return null;
        var tables = new Dictionary<string, string[][]>();
        var lines = new List<string>();
        object content;
        string title;
        switch (selection.Kind)
        {
            case "investigation" or "comparison" or "validation" or "implementation" or "dependencies" when selection.Run is { } run:
                var context = await LoadAsync(run, token);
                if (context is null) return null;
                var changes = new List<ChangeDetail>();
                foreach (var proposal in context.Recommendation.Changes.Where(x => selection.Change == null || x.Id == selection.Change))
                    if (await ChangeAsync(run, proposal.Id, token) is { } detail) changes.Add(detail);
                if (selection.Change is not null && changes.Count == 0) return null;
                var history = (await ReviewHistoryAsync(run, 0, token)).Items.Where(x => selection.Change is null || x.TargetId == selection.Change).ToArray();
                var intake = await teams.RequestAsync(context.Run.RequestId, token);
                var request = await requests.FindAsync(context.Run.RequestId, token);
                if (request is null) return null;
                title = "Investigation " + context.Run.RequestId;
                lines.AddRange([context.Recommendation.Summary, "Version " + context.Run.Version, "Provider " + context.Run.Provider,
                    "Status " + context.Run.State + (context.Stale ? " (outdated)" : ""), "Static findings and proposed validation",
                    "Reported behavior  " + (intake?.CurrentBehavior ?? request.OriginalMessage),
                    "Expected behavior  " + (intake?.ExpectedBehavior ?? "Awaiting confirmation"),
                    .. context.Recommendation.Findings.Select(x => $"{x.Status}  {x.Description}  {string.Join(", ", x.EvidenceIds)}"),
                    .. context.Recommendation.RootCauses.Select(x => "Candidate cause  " + x.Explanation),
                    .. context.Recommendation.Risks.Select(x => "Regression risk  " + x.Description),
                    .. context.Recommendation.Clarifications.Select(x => "Clarification  " + x.Question)]);
                foreach (var change in changes)
                {
                    lines.AddRange([change.Task.ChangeId + " " + change.Task.Component, change.Task.Status.ToString(),
                        change.Proposal.Source, change.Proposal.Snapshot, change.Proposal.Fingerprint, change.Proposal.Explanation,
                        "Original", change.Proposal.Existing, "Proposed", change.Proposal.Replacement,
                        .. change.Implementations.Select(x => "Implemented  " + x.Match + Environment.NewLine + x.Implementation.ActualCode),
                        .. change.Plan.Select(x => "Check  " + x.Description + "  Expected  " + x.Expected),
                        .. change.Results.Select(x => $"{x.State} ({x.Origin})  {x.Actual}  {x.Evidence}")]);
                }
                lines.AddRange(context.Evidence.Select(x => $"{x.Id}  {x.Kind}  {x.Name}  {x.Snapshot}  {x.Fingerprint}  {x.Limitation}"));
                lines.AddRange(history.Select(x => $"{x.At:u} {x.TargetId} {x.Decision} {x.Comment}"));
                tables["Proposed Changes"] = [TaskHeader, .. changes.Select(x => TaskCells(x.Task))];
                tables["Code Comparison"] = [["Change", "Component", "Source", "Snapshot", "Fingerprint", "Original", "Proposed", "Actual"],
                    .. changes.Select(x => new[] { x.Task.ChangeId, x.Task.Component, x.Proposal.Source, x.Proposal.Snapshot,
                        x.Proposal.Fingerprint, x.Proposal.Existing, x.Proposal.Replacement, x.Implementations.FirstOrDefault()?.Implementation.ActualCode ?? "" })];
                tables["Validation Plan"] = [["Change", "Check", "Expected"], .. changes.SelectMany(x => x.Plan.Select(p => new[] { x.Task.ChangeId, p.Description, p.Expected }))];
                tables["Validation Results"] = [["Change", "Check", "Result", "Origin", "Actual"], .. changes.SelectMany(x => x.Results.Select(p =>
                    new[] { x.Task.ChangeId, p.CheckId, p.State.ToString(), p.Origin.ToString(), p.Actual ?? "" }))];
                tables["Review History"] = [["Target", "Decision", "At", "Reviewer", "Comment"], .. history.Select(x =>
                    new[] { x.TargetId, x.Decision, x.At.ToString("u"), x.Actor, x.Comment })];
                var citations = changes.SelectMany(x => new[] { x.Proposal.TargetEvidenceId, x.Proposal.RequirementEvidenceId }
                    .Concat(x.Proposal.DependencyEvidenceIds).Concat(x.Plan.SelectMany(p => p.Evidence))).ToHashSet(StringComparer.Ordinal);
                var evidence = context.Evidence.Where(x => selection.Change is null || citations.Contains(x.Id)).ToArray();
                tables["Evidence"] = [["ID", "Name", "Kind", "Location", "Snapshot", "Fingerprint", "Limitations"], .. evidence.Select(x =>
                    new[] { x.Id, x.Name, x.Kind.ToString(), x.Location, x.Snapshot, x.Fingerprint, x.Limitation })];
                content = new { request = context.Run.RequestId, context.Run.Version, context.Run.Provider, context.Run.State, context.Stale,
                    Priority = request.Request.Priority, intake?.CurrentBehavior, intake?.ExpectedBehavior, intake?.ResolvedEffectiveDate,
                    context.Recommendation.Summary, context.Recommendation.Findings, context.Recommendation.RootCauses, context.Recommendation.Risks,
                    context.Recommendation.Clarifications, Changes = changes, History = history, Evidence = evidence };
                if (selection.Kind != "investigation")
                {
                    var names = selection.Kind switch
                    {
                        "comparison" => new[] { "Code Comparison" }, "validation" => ["Validation Plan", "Validation Results"],
                        "implementation" => ["Code Comparison", "Review History"], _ => ["Evidence"]
                    };
                    tables = tables.Where(x => names.Contains(x.Key, StringComparer.Ordinal)).ToDictionary(x => x.Key, x => x.Value);
                    if (selection.Kind == "dependencies")
                        tables["Evidence"] = [tables["Evidence"][0], .. tables["Evidence"].Skip(1).Where(x => x[2] is "Dependency" or "Impact")];
                    lines.Clear();
                    lines.AddRange(tables.SelectMany(x => x.Value.Select(row => string.Join("  ", row)).Prepend(x.Key)));
                    content = new { context.Run.RequestId, context.Run.Version, selection.Kind, Tables = tables };
                }
                break;
            case "tasks":
                var data = await GatherAsync(new(Report: selection.Report, Status: selection.Status), token);
                title = "Developer checklist";
                var tasks = Sort(data.Tasks, null).Take(150).ToArray();
                tables["Overview"] = [["Item", "Value"], ["Authorized tasks", tasks.Length.ToString()], ["Limited", (data.Limited || data.Tasks.Length > 150).ToString()]];
                tables["Open Requests"] = [["Request", "Report", "Title", "State"], .. data.Requests.Select(x => new[] { x.Id, x.Report ?? "", x.Title, x.State })];
                tables["Proposed Changes"] = [TaskHeader, .. tasks.Select(TaskCells)];
                tables["Approved Changes"] = [TaskHeader, .. tasks.Where(x => x.Status is WorkStatus.AwaitingImplementation or WorkStatus.AwaitingValidation or
                    WorkStatus.Validated or WorkStatus.Closed or WorkStatus.ValidationFailed).Select(TaskCells)];
                tables["Awaiting Implementation"] = [TaskHeader, .. tasks.Where(x => x.Status == WorkStatus.AwaitingImplementation).Select(TaskCells)];
                tables["Validation Plan"] = [["Run", "Change", "Check"], .. tasks.SelectMany(x => x.Validation.Select(c => new[] { x.RunId.ToString(), x.ChangeId, c }))];
                tables["Validation Results"] = [["Run", "Change", "Check", "Status"], .. data.Events.Where(x => x.Kind == "validation" &&
                    tasks.Any(t => t.RunId == x.RunId && t.ChangeId == x.TargetId)).Take(150).Select(x =>
                    {
                        var result = Unpack<ValidationObservation>(x.Payload);
                        return new[] { x.RunId.ToString(), x.TargetId, result.CheckId, result.State.ToString() };
                    })];
                tables["Dependencies"] = [["Run", "Change", "Evidence reference"], .. tasks.SelectMany(x => x.Dependencies.Select(d => new[] { x.RunId.ToString(), x.ChangeId, d }))];
                tables["Clarifications"] = [["Request", "Title"], .. data.Requests.Where(x => x.State == "Requires clarification").Select(x => new[] { x.Id, x.Title })];
                lines.AddRange(tasks.Take(100).Select(x => $"{x.RequestId}  {x.Report}  {x.Component}  {x.Status}  {x.Action}"));
                content = new { Tasks = tasks, Requests = data.Requests, data.Limited };
                break;
            case "daily" or "weekly":
                var summary = await SummaryAsync(selection.From, selection.To, selection.Zone, selection.Kind == "weekly", token);
                title = selection.Kind == "weekly" ? "Weekly Developer Summary" : "Daily Developer Summary";
                lines.Add($"{summary.From:yyyy-MM-dd} to {summary.Through:yyyy-MM-dd} ({summary.TimeZone})");
                lines.AddRange(summary.Counts.Select(x => $"{x.Key}  {x.Value}"));
                lines.AddRange(summary.HighPriority.Select(x => $"{x.RequestId}  {x.Component}  {x.Action}"));
                tables["Overview"] = [["Metric", "Value"], .. summary.Counts.Select(x => new[] { x.Key, x.Value.ToString() })];
                tables["High priority"] = [TaskHeader, .. summary.HighPriority.Select(TaskCells)];
                content = summary;
                break;
            case "rules" when selection.Series is { } series:
                var rules = (await RuleHistoryAsync(series, 0, token)).Items;
                if (rules.Count == 0) return null;
                title = "Business rule history";
                lines.AddRange(rules.Select(x => $"{x.Version}  {x.Title}  {x.Starts:yyyy-MM-dd} to {x.Ends:yyyy-MM-dd}  {x.Calculation}  {x.Source}"));
                tables["Business rules"] = [["Version", "Rule", "Definition", "Source"], .. rules.Select(x => new[] { x.Version.ToString(), x.Title, x.Calculation, x.Source })];
                content = rules;
                break;
            default: return null;
        }
        var digest = Hash(Pack(new { title, content, tables, actor.TenantId, actor.ObjectId }));
        return new(title, content, lines.ToArray(), tables, digest);
    }

    private static readonly string[] TaskHeader = ["Run", "Change", "Request", "Report", "Format", "Component", "Environment", "Priority", "Status", "Assigned", "Due", "Action"];
    private static string[] TaskCells(DeveloperTask x) => [x.RunId.ToString(), x.ChangeId, x.RequestId, x.Report,
        x.Format?.ToString() ?? "", x.Component, x.Environment ?? "", (x.ConfirmedPriority ?? x.SuggestedPriority).ToString(),
        x.Status.ToString(), x.Developer ?? "", x.Due?.ToString("yyyy-MM-dd") ?? "", x.Action];

    public async Task<Guid?> SaveExportAsync(ExportSelection selection, string format, string digest, byte[] bytes, int minutes,
        CancellationToken token)
    {
        if (Subject is not { } actor || bytes.Length is < 1 or > 4_000_000 || (await ExportDataAsync(selection, token))?.Digest != digest) return null;
        var now = clock.GetUtcNow();
        var row = new ExportRow { Tenant = actor.TenantId, Owner = actor.ObjectId, RunId = selection.Run, Selection = Pack(selection),
            Format = format, Digest = digest, Contents = bytes, Created = now, Expires = now.AddMinutes(Math.Clamp(minutes, 1, 1440)) };
        db.DeveloperExports.Add(row);
        return await Save(token) ? row.Id : null;
    }

    public async Task<ExportDownload?> DownloadAsync(Guid id, CancellationToken token)
    {
        if (Subject is not { } actor) return null;
        var row = await db.DeveloperExports.SingleOrDefaultAsync(x => x.Id == id && x.Tenant == actor.TenantId && x.Owner == actor.ObjectId, token);
        if (row?.Contents is not { } bytes || row.Expires <= clock.GetUtcNow() || row.Deleted.HasValue ||
            (await ExportDataAsync(Unpack<ExportSelection>(row.Selection), token))?.Digest != row.Digest) return null;
        row.Accessed = clock.GetUtcNow();
        return await Save(token) ? new(row.Id, row.Format, bytes) : null;
    }

    public async Task<bool> DeleteExportAsync(Guid id, CancellationToken token)
    {
        if (Subject is not { } actor) return false;
        var row = await db.DeveloperExports.SingleOrDefaultAsync(x => x.Id == id && x.Tenant == actor.TenantId && x.Owner == actor.ObjectId, token);
        if (row?.Contents is null) return false;
        row.Contents = null;
        row.Deleted = clock.GetUtcNow();
        return await Save(token);
    }

    public async Task PurgeExpiredExportsAsync(CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var expired = await db.DeveloperExports.Where(x => x.Expires <= now && x.Contents != null).Take(100).ToListAsync(token);
        foreach (var row in expired) { row.Contents = null; row.Deleted = now; }
        if (expired.Count > 0) await Save(token);
    }
}
