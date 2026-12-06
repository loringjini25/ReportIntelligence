using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ReportIntelligence.AI;
using ReportIntelligence.Application;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.Data;

public sealed record ReviewInput(ReviewTarget Target, string TargetId, WorkAction Action, int Revision, string? Comment = null,
    WorkPriority? Priority = null, int? Order = null, string? Developer = null, DateOnly? Due = null);
public sealed record ValidationInput(string Check, string? Actual, string? Evidence, string? Limitation,
    ValidationState State, string? ExpectedTable = null, string? ActualTable = null, string? Keys = null, string? Columns = null);

public sealed partial class DeveloperWorkspace(WorkspaceDb db, WorkspaceMode mode, IWorkspaceIdentity identity,
    WorkspaceGrants grants, AiInvestigations ai, IInvestigationReader requests, ITeamsRead teams,
    ReportingEngine reports, ITechnicalRead technical, IReportCatalog catalog, TimeProvider clock) : IDeveloperRead
{
    private WorkspaceSubject? Subject => mode.Synthetic ? new(Guid.Empty, Guid.Empty) : identity.Subject;
    private static readonly JsonSerializerOptions Json = RecommendationContract.Json;
    private static string Pack<T>(T value) => JsonSerializer.Serialize(value, Json);
    private static T Unpack<T>(string json) => JsonSerializer.Deserialize<T>(json, Json)!;
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string? Clean(string? value, int size) => string.IsNullOrWhiteSpace(value) ? null :
        AiEvidenceCollector.Safe(value.Trim(), size);
    private static bool Safe(string? value, int size) => value is null || value.Length <= size && !AiProcessingPolicy.ContainsCredential(value);
    private static bool Id(string? value) => value is { Length: > 0 and <= 64 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    private sealed record Context(AiRunRow Run, InvestigationSummary Recommendation, AiEvidence[] Evidence, bool Stale);

    private async Task<Context?> LoadAsync(Guid runId, CancellationToken token, bool tracked = false)
    {
        var query = tracked ? ai.Visible : ai.Visible.AsNoTracking();
        var run = await query.SingleOrDefaultAsync(x => x.Id == runId, token);
        if (run?.Recommendation is null || run.State is AiRunState.Queued or AiRunState.Running or AiRunState.Failed or AiRunState.Cancelled) return null;
        var availability = await ai.AvailabilityAsync(run, token);
        if (availability == EvidenceAvailability.Revoked) return null;
        var context = new Context(run, Unpack<InvestigationSummary>(run.Recommendation),
            run.Evidence is { } evidence ? Unpack<AiPacket>(evidence).Evidence : [], run.State == AiRunState.Outdated || availability == EvidenceAvailability.Changed);
        return await AttachedEvidenceVisible(context, token) ? context : null;
    }

    private async Task<bool> AttachedEvidenceVisible(Context context, CancellationToken token)
    {
        var rows = await db.DeveloperEvents.AsNoTracking().Where(x => x.RunId == context.Run.Id &&
            (x.Kind == "implementation" || x.Kind == "validation")).OrderByDescending(x => x.Sequence).Take(501).ToArrayAsync(token);
        if (rows.Length > 500) return false;
        foreach (var row in rows)
        {
            if (row.Kind == "implementation" && Unpack<ManualImplementation>(row.Payload) is { Snapshot: not null } actual &&
                context.Recommendation.Changes.SingleOrDefault(x => x.Id == row.TargetId) is { } proposal &&
                (await ActualAsync(context, proposal, actual, token)).ActualCode is null) return false;
            if (row.Kind != "validation" || Unpack<ValidationObservation>(row.Payload).ControlledSource is not { } source) continue;
            if (Subject is not { } actor || !await db.TechnicalSources.AnyAsync(x => x.Id == source && x.TenantId == actor.TenantId && x.Enabled, token) ||
                !await db.ResourceGrants.AnyAsync(x => x.Kind == WorkspaceResourceKind.TechnicalSource && x.ResourceId == source.ToString("N") &&
                    x.TenantId == actor.TenantId && x.ObjectId == actor.ObjectId, token)) return false;
        }
        return true;
    }

    public async Task<ChangeDetail?> ChangeAsync(Guid run, string change, CancellationToken token)
    {
        var context = await LoadAsync(run, token);
        var proposal = context?.Recommendation.Changes.SingleOrDefault(x => x.Id == change);
        if (context is null || proposal is null) return null;
        var row = await db.DeveloperTasks.AsNoTracking().SingleOrDefaultAsync(x => x.RunId == run && x.ChangeId == change, token);
        var events = await db.DeveloperEvents.AsNoTracking().Where(x => x.RunId == run && x.TargetId == change)
            .OrderByDescending(x => x.Sequence).Take(100).ToListAsync(token);
        var implementations = new List<ImplementationView>();
        foreach (var entry in events.Where(x => x.Kind == "implementation").Take(10))
        {
            var implementation = Unpack<ManualImplementation>(entry.Payload);
            var visible = await ActualAsync(context, proposal, implementation, token);
            var match = Match(proposal, visible.ActualCode);
            implementations.Add(new(entry.At, visible, match, visible.ActualCode is { } code
                ? CodeComparison.From(proposal with { Existing = proposal.Replacement, Replacement = code }) : null));
        }
        return new(TaskInfo(context, proposal, row), proposal, implementations.ToArray(), Plan(context, proposal, events),
            events.Where(x => x.Kind == "validation").Take(24).Select(x => Unpack<ValidationObservation>(x.Payload)).ToArray(),
            events.Where(x => x.Kind == "review").Take(24).Select(x => Unpack<ReviewEntry>(x.Payload)).ToArray());
    }

    public async Task<bool> ReviewAsync(Guid runId, ReviewInput input, CancellationToken token)
    {
        if (Subject is not { } actor || !Enum.IsDefined(input.Action) || !Enum.IsDefined(input.Target) ||
            !Safe(input.Comment, 1800) || !Safe(input.Developer, 120) || input.Order is < 0 or > 999 ||
            input.Priority is { } priority && !Enum.IsDefined(priority)) return false;
        await using var transaction = db.Database.IsSqlServer() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token) : null;
        var context = await LoadAsync(runId, token, true);
        if (context is null) return false;
        var (targetId, evidence, proposal) = Resolve(context, input);
        if (targetId is null || input.Target == ReviewTarget.Change && proposal is null) return false;
        if (input.Action == WorkAction.Approve && (context.Stale || context.Recommendation.Clarifications.Length != 0 ||
            await db.AiRuns.AnyAsync(x => x.Tenant == context.Run.Tenant && x.RequestId == context.Run.RequestId &&
                x.CreatedAt > context.Run.CreatedAt, token))) return false;
        if (input.Action == WorkAction.Approve && proposal is not null)
        {
            var source = context.Evidence.SingleOrDefault(x => x.Id == proposal.TargetEvidenceId);
            if (source is null || !source.Complete || source.Fingerprint != proposal.Fingerprint || source.Snapshot != proposal.Snapshot ||
                !RecommendationContract.Editable(source, context.Run.Scope, context.Run.Selection)) return false;
        }
        var eventRows = db.DeveloperEvents.Where(x => x.RunId == runId && x.TargetId == targetId && x.Kind == "review");
        var previous = await eventRows.OrderByDescending(x => x.Sequence).Select(x => x.Payload).FirstOrDefaultAsync(token);
        var task = proposal is null ? null : await GetTask(runId, proposal.Id, token);
        var revision = task?.Revision ?? (previous is null ? 0 : Unpack<ReviewEntry>(previous).ProposalVersion);
        if (revision != input.Revision) return false;
        var old = task?.Status ?? (previous is null ? WorkStatus.PendingReview :
            Enum.Parse<WorkStatus>(Unpack<ReviewEntry>(previous).Current));
        var next = Transition(old, input.Action);
        if (proposal is null && next == WorkStatus.AwaitingImplementation) next = WorkStatus.ApprovedRecommendation;
        if (input.Target == ReviewTarget.Investigation && old == WorkStatus.ApprovedRecommendation && input.Action == WorkAction.Close)
        {
            var tasks = await db.DeveloperTasks.Where(x => x.RunId == runId).ToListAsync(token);
            if (context.Recommendation.Changes.All(x => tasks.Any(t => t.ChangeId == x.Id && t.Status is
                WorkStatus.Closed or WorkStatus.Rejected or WorkStatus.Cancelled or WorkStatus.Duplicate or WorkStatus.Superseded))) next = WorkStatus.Closed;
        }
        if (next is not { } nextStatus || proposal is null && (input.Action == WorkAction.Prioritize ||
            input.Action == WorkAction.Close && input.Target != ReviewTarget.Investigation)) return false;
        if (task is not null)
        {
            task.Status = nextStatus;
            task.Revision++;
            if (input.Action == WorkAction.Prioritize)
            {
                task.Priority = input.Priority;
                task.Order = input.Order ?? task.Order;
                task.Developer = Clean(input.Developer, 120);
                task.Due = input.Due;
            }
        }
        var at = clock.GetUtcNow();
        await Append(context.Run, "review", targetId, at, sequence => new ReviewEntry(sequence, context.Run.Version,
            revision + 1, input.Target, targetId, input.Action.ToString(), old.ToString(), nextStatus.ToString(), actor.ObjectId.ToString("D"),
            at, Clean(input.Comment, 1800) ?? "", evidence, proposal?.Component, proposal?.Snapshot, proposal?.Fingerprint), token);
        if (!await Save(token)) return false;
        if (transaction is not null) await transaction.CommitAsync(token);
        return true;
    }

    public async Task<bool> ImplementAsync(Guid run, string change, int revision, ManualImplementation input, CancellationToken token)
    {
        if (Subject is not { } actor || input.ImplementedAt == default || input.ImplementedAt > clock.GetUtcNow().AddMinutes(5) ||
            input.Description is not { Length: > 0 } || input.Environment is not { Length: > 0 } ||
            !Safe(input.ActualCode, 6000) || !Safe(input.Description, 1600) || !Safe(input.Environment, 80) ||
            !Safe(input.SourceReference, 300) || !Safe(input.Revision, 128) || !Safe(input.ReportVersion, 130) ||
            !Safe(input.ObjectVersion, 130) || !Safe(input.Notes, 1000) || !Safe(input.Deviations, 1000) ||
            input.ActualCode is null && input.SourceReference is null && input.Snapshot is null) return false;
        var context = await LoadAsync(run, token, true);
        var proposal = context?.Recommendation.Changes.SingleOrDefault(x => x.Id == change);
        if (context is null || proposal is null) return false;
        var task = await db.DeveloperTasks.SingleOrDefaultAsync(x => x.RunId == run && x.ChangeId == change, token);
        if (task is null || task.Revision != revision || task.Status is not
            (WorkStatus.AwaitingImplementation or WorkStatus.ValidationFailed or WorkStatus.ValidationInconclusive)) return false;
        var record = input with { ImplementedBy = actor.ObjectId.ToString("D"), Fingerprint = input.ActualCode is null ? null : Hash(input.ActualCode) };
        if (record.Snapshot is not null)
        {
            record = await ActualAsync(context, proposal, record with { ActualCode = null }, token);
            if (record.ActualCode is null) return false;
            // Authorized source code is resolved on read and is never duplicated into the implementation event.
            record = record with { ActualCode = null };
        }
        await Append(context.Run, "implementation", change, clock.GetUtcNow(), _ => record, token);
        await Advance(context, proposal, task, WorkStatus.AwaitingValidation, "Manual implementation recorded", input.Notes, actor, token);
        return await Save(token);
    }

    public Task<bool> ValidateAsync(Guid run, string change, int revision, ValidationInput input, CancellationToken token) =>
        RecordValidation(run, change, revision, input, null, null, token);

    public async Task<bool> ValidateSqlAsync(Guid run, string change, int revision, string checkId, Guid source, string operation,
        DateOnly? from, DateOnly? to, IApprovedValidationProvider validator, CancellationToken token)
    {
        if (!Id(operation) || await ChangeAsync(run, change, token) is not { } detail || detail.Task.Revision != revision ||
            detail.Task.Status is not (WorkStatus.AwaitingValidation or WorkStatus.ValidationFailed or WorkStatus.ValidationInconclusive) ||
            detail.Plan.SingleOrDefault(x => x.Id == checkId) is not { Method: not ValueKind.Text } check ||
            !await db.TechnicalSourceReports.AnyAsync(x => x.SourceId == source && x.ReportId == detail.Task.ReportId, token) ||
            !await db.TechnicalSources.AnyAsync(x => x.Id == source && x.Environment == check.Environment, token)) return false;
        if (technical is not TechnicalEngine engine) return false;
        var aggregate = await engine.ValidateAsync(source, operation, from, to, validator, token);
        var evidence = $"Approved SQL Server operation {operation} on source {source:D}.";
        return await RecordValidation(run, change, revision, new ValidationInput(checkId, aggregate, evidence, null,
            ValidationState.Passed), evidence, source, token);
    }

    internal async Task<bool> RecordValidation(Guid run, string change, int revision, ValidationInput input, string? approvedSqlEvidence,
        Guid? approvedSqlSource, CancellationToken token)
    {
        if (Subject is not { } actor || !Enum.IsDefined(input.State) || input.Check is not { Length: > 0 and <= 64 } ||
            !Safe(input.Actual, 5000) || !Safe(input.Evidence, 1600) || !Safe(input.Limitation, 900) ||
            !Safe(input.ExpectedTable, 48000) || !Safe(input.ActualTable, 48000)) return false;
        var context = await LoadAsync(run, token, true);
        var proposal = context?.Recommendation.Changes.SingleOrDefault(x => x.Id == change);
        if (context is null || proposal is null) return false;
        var task = await db.DeveloperTasks.SingleOrDefaultAsync(x => x.RunId == run && x.ChangeId == change, token);
        if (task is null || task.Revision != revision || task.Status is not
            (WorkStatus.AwaitingValidation or WorkStatus.ValidationFailed or WorkStatus.ValidationInconclusive or WorkStatus.Validated)) return false;
        var events = await db.DeveloperEvents.AsNoTracking().Where(x => x.RunId == run && x.TargetId == change)
            .OrderByDescending(x => x.Sequence).Take(100).ToListAsync(token);
        var plan = Plan(context, proposal, events);
        var check = plan.SingleOrDefault(x => x.Id == input.Check);
        if (check is null) return false;
        var imported = input.ActualTable is not null || input.ExpectedTable is not null;
        var state = input.State;
        ValidationComparison? comparison = null;
        if (imported)
        {
            if (input is not { ActualTable: { } actual, ExpectedTable: { } expected, Keys: { Length: <= 400 } keys, Columns: { Length: <= 900 } mapping }) return false;
            try
            {
                var map = mapping.Split(',', StringSplitOptions.TrimEntries).Select(x => x.Split('=', StringSplitOptions.TrimEntries))
                    .ToDictionary(x => x[0], x => x.Length == 2 ? x[1] : x[0], StringComparer.Ordinal);
                comparison = ValidationComparer.Table(expected, actual, keys.Split(',', StringSplitOptions.TrimEntries), map, check.Method, check.Tolerance);
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or ArgumentException) { return false; }
            state = comparison.Matches ? ValidationState.Passed : comparison.Incomplete || comparison.Duplicate + comparison.Incompatible > 0
                ? ValidationState.Inconclusive : ValidationState.Failed;
        }
        else if (state is ValidationState.Passed or ValidationState.Failed or ValidationState.PartiallyPassed)
        {
            if (string.IsNullOrWhiteSpace(input.Evidence) || input.Actual is null) return false;
            comparison = ValidationComparer.Scalar(check.Expected, input.Actual, check.Method, check.Tolerance);
            if (check.Method != ValueKind.Text) state = comparison.Matches ? ValidationState.Passed :
                comparison.Incompatible > 0 ? ValidationState.Inconclusive : ValidationState.Failed;
        }
        var now = clock.GetUtcNow();
        var observed = state is not (ValidationState.NotExecuted or ValidationState.Blocked or ValidationState.NotApplicable);
        var result = new ValidationObservation(check.Id, state, imported ? ValidationOrigin.Imported :
            approvedSqlEvidence is null ? ValidationOrigin.Manual : ValidationOrigin.ApprovedSqlServer,
            observed ? now : null, observed ? actor.ObjectId.ToString("D") : null, input.Actual,
            Clean(approvedSqlEvidence ?? input.Evidence, 1600), Clean(input.Limitation, 900), comparison, approvedSqlSource);
        var latest = events.Where(x => x.Kind == "validation").Select(x => Unpack<ValidationObservation>(x.Payload))
            .Prepend(result).DistinctBy(x => x.CheckId).ToDictionary(x => x.CheckId);
        var next = plan.All(x => latest.GetValueOrDefault(x.Id)?.State is ValidationState.Passed or ValidationState.NotApplicable) &&
            plan.Any(x => latest.GetValueOrDefault(x.Id)?.State == ValidationState.Passed) ? WorkStatus.Validated :
            latest.Values.Any(x => x.State is ValidationState.Failed or ValidationState.PartiallyPassed) ? WorkStatus.ValidationFailed :
            latest.Values.Any(x => x.State is ValidationState.Inconclusive or ValidationState.Blocked) ? WorkStatus.ValidationInconclusive :
            WorkStatus.AwaitingValidation;
        await Append(context.Run, "validation", change, now, _ => result, token, false);
        await Advance(context, proposal, task, next, "Validation result recorded", result.Evidence, actor, token);
        return await Save(token);
    }

    public async Task<bool> SaveCheckAsync(Guid run, string change, int revision, ValidationCheck check, CancellationToken token)
    {
        if (Subject is not { } actor || !ValidCheck(check)) return false;
        var context = await LoadAsync(run, token, true);
        var proposal = context?.Recommendation.Changes.SingleOrDefault(x => x.Id == change);
        if (context is null || proposal is null) return false;
        var task = await db.DeveloperTasks.SingleOrDefaultAsync(x => x.RunId == run && x.ChangeId == change, token);
        if (task is null || task.Revision != revision || task.Status is not
            (WorkStatus.AwaitingImplementation or WorkStatus.AwaitingValidation or WorkStatus.ValidationFailed or WorkStatus.ValidationInconclusive)) return false;
        var count = await db.DeveloperEvents.CountAsync(x => x.RunId == run && x.TargetId == change && x.Kind == "plan", token);
        if (count >= 18) return false;
        var newCheck = check with { Id = "manual-" + Guid.NewGuid().ToString("N"), Evidence = proposal.DependencyEvidenceIds };
        await Append(context.Run, "plan", change, clock.GetUtcNow(), _ => newCheck, token);
        task.Revision++;
        return await Save(token);
    }

    private static bool ValidCheck(ValidationCheck check) => check.Description is { Length: > 0 } && check.Expected is { Length: > 0 } &&
        Safe(check.Description, 600) && Safe(check.Expected, 1000) && Safe(check.Preconditions, 600) && Safe(check.Parameters, 600) &&
        Safe(check.Filters, 600) && Safe(check.Slicers, 600) && Safe(check.Dataset, 400) && Safe(check.Environment, 80) &&
        Safe(check.ReportVersion, 130) && check.Tolerance is >= 0 and <= 1_000_000 && Enum.IsDefined(check.Method);

    private async Task<ManualImplementation> ActualAsync(Context context, ProposedModification proposal, ManualImplementation record, CancellationToken token)
    {
        if (record.Snapshot is not { } snapshot) return record;
        var source = context.Evidence.SingleOrDefault(x => x.Id == proposal.TargetEvidenceId);
        string? code = null;
        if (source?.Kind == EvidenceKind.ReportComponent &&
            await reports.GraphSnapshotAsync(context.Run.ReportId, snapshot, token) is { } graph &&
            graph.Overview.Report.Environment == record.Environment)
            code = graph.Components.SingleOrDefault(x => x.Id == source.ResourceId)?.Definition;
        else if (source?.Kind is EvidenceKind.DatabaseObject or EvidenceKind.RepositoryFile &&
            await technical.DefinitionAsync(source.ResourceId, snapshot, 0, 0, token) is { NextOffset: null } definition &&
            record.Environment == definition.Object.Environment) code = definition.Code;
        if (code is not null)
        {
            var safe = AiProcessingPolicy.Redact(code);
            code = code.Length <= 6000 && safe == code ? code : null;
        }
        return record with { ActualCode = code, Fingerprint = code is null ? null : Hash(code) };
    }

    private static string Match(ProposedModification proposal, string? actual)
    {
        if (actual is null) return "Source unavailable";
        static string Normalize(string value) => value.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();
        var captured = Normalize(actual);
        if (captured == Normalize(proposal.Replacement)) return "Exact textual match";
        if (captured == Normalize(proposal.Existing)) return "Proposed change missing";
        var target = CodeComparison.From(proposal);
        return target.AddedLines.Length > 0 && target.AddedLines.Count(x => captured.Contains(x, StringComparison.Ordinal)) == target.AddedLines.Length
            ? "Proposed lines present with additional edits" : target.AddedLines.Any(x => captured.Contains(x, StringComparison.Ordinal))
                ? "Partial textual match" : "Different implementation";
    }

    private DeveloperTask TaskInfo(Context context, ProposedModification proposal, DeveloperTaskRow? row)
    {
        var status = row?.Status ?? WorkStatus.PendingReview;
        var report = catalog.Reports.FirstOrDefault(x => x.Report.Id == context.Run.ReportId)?.Report.Name ?? context.Run.ReportId;
        var stale = context.Stale;
        return new(context.Run.Id, proposal.Id, context.Run.RequestId, context.Run.Version, row?.Revision ?? 0,
            context.Run.ReportId, report, proposal.Format, proposal.Environment, proposal.Component, proposal.Language,
            stale && status is WorkStatus.PendingReview or WorkStatus.AwaitingImplementation ? WorkStatus.Outdated : status,
            (WorkPriority)Math.Clamp(proposal.Priority, 1, 4), row?.Priority, row?.Order ?? 100, row?.Developer, row?.Due,
            proposal.Explanation, proposal.DependencyEvidenceIds, proposal.ValidationDescriptions, stale)
        {
            Complexity = proposal.DependencyEvidenceIds.Length >= 4 || proposal.Replacement.Length >= 1500 ? "High" :
                proposal.DependencyEvidenceIds.Length > 0 || proposal.Replacement.Length >= 400 ? "Medium" : "Low",
            Prerequisites = Prerequisites(context, proposal)
        };
    }

    private static string[] Prerequisites(Context context, ProposedModification proposal)
    {
        var current = context.Evidence.FirstOrDefault(x => x.Id == proposal.TargetEvidenceId);
        if (current?.Kind != EvidenceKind.ReportComponent) return [];
        return context.Recommendation.Changes.Where(candidate => candidate.Id != proposal.Id &&
            context.Evidence.FirstOrDefault(x => x.Id == candidate.TargetEvidenceId) is { Kind: EvidenceKind.DatabaseObject } technical &&
            context.Evidence.Any(edge => edge.Kind == EvidenceKind.Impact && edge.ResourceId == technical.ResourceId &&
                edge.ParentId == context.Run.ReportId)).Select(x => x.Id).ToArray();
    }

    private static ValidationCheck[] Plan(Context context, ProposedModification proposal, List<DeveloperEventRow> events)
    {
        var checks = context.Recommendation.Validation.Select((x, index) => new ValidationCheck("scenario-" + (index + 1), x.Description, x.ExpectedResult,
            null, null, null, null, null, ValueKind.Text, 0, proposal.Environment, proposal.Snapshot, x.EvidenceIds))
            .Where(x => x.Evidence.Contains(proposal.TargetEvidenceId) ||
                proposal.ValidationDescriptions.Contains(x.Description, StringComparer.Ordinal)).ToArray();
        if (checks.Length == 0) checks = proposal.ValidationDescriptions.Select((x, i) => new ValidationCheck("check-" + (i + 1), x,
            "The authorized reviewer confirms the intended behavior.", null, null, null, null, null, ValueKind.Text, 0, proposal.Environment,
            proposal.Snapshot, [proposal.TargetEvidenceId])).ToArray();
        return [.. checks, .. events.Where(x => x.Kind == "plan").Reverse().Select(x => Unpack<ValidationCheck>(x.Payload))];
    }

    private static (string? Target, string[] Evidence, ProposedModification? Proposal) Resolve(Context context, ReviewInput input)
    {
        var rec = context.Recommendation;
        if (input.Target == ReviewTarget.Investigation) return ("investigation", rec.Findings.SelectMany(x => x.EvidenceIds).Distinct().Take(32).ToArray(), null);
        if (input.Target == ReviewTarget.Change && rec.Changes.SingleOrDefault(x => x.Id == input.TargetId) is { } p)
            return (p.Id, [p.TargetEvidenceId, p.RequirementEvidenceId, ..p.DependencyEvidenceIds], p);
        if (input.Target == ReviewTarget.Finding && rec.Findings.SingleOrDefault(x => x.Id == input.TargetId) is { } finding)
            return ("finding/" + finding.Id, finding.EvidenceIds, null);
        if (int.TryParse(input.TargetId, out var i) && i >= 0)
        {
            if (input.Target == ReviewTarget.Risk && i < rec.Risks.Length) return ("risk/" + i, rec.Risks[i].EvidenceIds, null);
            if (input.Target == ReviewTarget.Scenario && i < rec.Validation.Length) return ("scenario/" + i, rec.Validation[i].EvidenceIds, null);
        }
        return (null, [], null);
    }

    private static WorkStatus? Transition(WorkStatus from, WorkAction action) => (from, action) switch
    {
        (_, WorkAction.Comment or WorkAction.Prioritize) => from,
        (WorkStatus.PendingReview or WorkStatus.Reopened, WorkAction.Approve) => WorkStatus.AwaitingImplementation,
        (WorkStatus.PendingReview or WorkStatus.Reopened, WorkAction.Reject) => WorkStatus.Rejected,
        (WorkStatus.PendingReview or WorkStatus.Reopened, WorkAction.Clarify) => WorkStatus.Clarification,
        (WorkStatus.PendingReview or WorkStatus.Reopened, WorkAction.Investigate) => WorkStatus.FurtherInvestigation,
        (WorkStatus.PendingReview or WorkStatus.Reopened, WorkAction.Revise) => WorkStatus.Revision,
        (WorkStatus.PendingReview or WorkStatus.Reopened or WorkStatus.AwaitingImplementation, WorkAction.Defer) => WorkStatus.Deferred,
        (WorkStatus.PendingReview or WorkStatus.Reopened or WorkStatus.AwaitingImplementation, WorkAction.Cancel) => WorkStatus.Cancelled,
        (WorkStatus.PendingReview or WorkStatus.Reopened, WorkAction.Duplicate) => WorkStatus.Duplicate,
        (WorkStatus.AwaitingImplementation or WorkStatus.PendingReview, WorkAction.Supersede) => WorkStatus.Superseded,
        (WorkStatus.Validated, WorkAction.Close) => WorkStatus.Closed,
        (WorkStatus.Rejected or WorkStatus.Closed or WorkStatus.Deferred or WorkStatus.Cancelled or WorkStatus.Clarification or
            WorkStatus.FurtherInvestigation or WorkStatus.Revision or WorkStatus.ValidationFailed, WorkAction.Reopen) => WorkStatus.Reopened,
        _ => null
    };

    private async Task<DeveloperTaskRow> GetTask(Guid run, string change, CancellationToken token)
    {
        var row = await db.DeveloperTasks.SingleOrDefaultAsync(x => x.RunId == run && x.ChangeId == change, token);
        if (row is not null) return row;
        row = new() { RunId = run, ChangeId = change, Order = 100 };
        db.DeveloperTasks.Add(row);
        return row;
    }

    private async Task Advance(Context context, ProposedModification proposal, DeveloperTaskRow task, WorkStatus state, string action,
        string? comment, WorkspaceSubject actor, CancellationToken token)
    {
        var previous = task.Status;
        task.Status = state;
        task.Revision++;
        var now = clock.GetUtcNow();
        await Append(context.Run, "review", proposal.Id, now, sequence => new ReviewEntry(sequence, context.Run.Version, task.Revision, ReviewTarget.Change,
            proposal.Id, action, previous.ToString(), state.ToString(), actor.ObjectId.ToString("D"), now, Clean(comment, 1800) ?? "",
            [proposal.TargetEvidenceId, proposal.RequirementEvidenceId], proposal.Component, proposal.Snapshot, proposal.Fingerprint), token);
    }

    private async Task Append<T>(AiRunRow run, string kind, string target, DateTimeOffset at, Func<int,T> payload,
        CancellationToken token, bool advance = true)
    {
        var max = await db.DeveloperEvents.Where(x => x.RunId == run.Id).MaxAsync(x => (int?)x.Sequence, token) ?? 0;
        max = Math.Max(max, db.DeveloperEvents.Local.Where(x => x.RunId == run.Id).Select(x => x.Sequence).DefaultIfEmpty().Max());
        var sequence = max + 1;
        db.DeveloperEvents.Add(new() { RunId = run.Id, Sequence = sequence, TargetId = target, Kind = kind, At = at, Payload = Pack(payload(sequence)) });
        if (advance) run.Revision++;
    }

    private async Task<bool> Save(CancellationToken token)
    {
        try { await db.SaveChangesAsync(token); return true; }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return false; }
    }

    private static Page<T> Slice<T>(IEnumerable<T> items, int offset, int size = 15)
    {
        offset = Math.Clamp(offset, 0, ReadWorkspace.MaxOffset);
        var selected = items.Skip(offset).Take(size + 1).ToArray();
        return new(selected.Take(size).ToArray(), ReadWorkspace.NextOffset(offset, size, selected.Length));
    }
}
