using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReportIntelligence.AI;
using ReportIntelligence.Application;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

public enum AiAction { Cancel, Resume, Approve, Reject, RequestRevision }

public sealed record BusinessRuleDraft(Guid? Series, int PreviousVersion, string ReportId, string? ComponentId, string? TechnicalObjectId,
    string Title, string Description, string Calculation, DateOnly? Starts, DateOnly? Ends, bool Approved, string Source,
    DataClassification Classification, RuleLifecycle? State = null, string? Area = null, string? Category = null);

public sealed partial class AiInvestigations : IAiInvestigationRead
{
    private readonly WorkspaceDb db;
    private readonly WorkspaceMode mode;
    private readonly IWorkspaceIdentity identity;
    private readonly AiWorkerIdentity worker;
    private readonly WorkspaceGrants grants;
    private readonly IInvestigationReader requests;
    private readonly ITeamsRead teams;
    private readonly ReportingEngine reports;
    private readonly ITechnicalRead technical;
    private readonly AiOptions options;
    private readonly IAiProvider[] providers;
    private readonly AiEvidenceCollector collector;

    [ActivatorUtilitiesConstructor]
    public AiInvestigations(WorkspaceDb db, WorkspaceMode mode, IWorkspaceIdentity identity, AiWorkerIdentity worker,
        WorkspaceGrants grants, IInvestigationReader requests, ITeamsRead teams, ReportingEngine reports,
        ITechnicalRead technical, AiOptions options, IEnumerable<IAiProvider> providers)
    {
        this.db = db;
        this.mode = mode;
        this.identity = identity;
        this.worker = worker;
        this.grants = grants;
        this.requests = requests;
        this.teams = teams;
        this.reports = reports;
        this.technical = technical;
        this.options = options;
        this.providers = providers.ToArray();
        collector = new(db, options, mode, reports, teams, technical);
    }

    private WorkspaceSubject? Subject => mode.Synthetic ? new(Guid.Empty, Guid.Empty) : identity.Subject;
    private static readonly JsonSerializerOptions Json = RecommendationContract.Json;
    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);
    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Json)!;
    private static bool ValidId(string? value) => value is { Length: > 0 and <= 64 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    internal IQueryable<AiRunRow> Visible
    {
        get
        {
            var permitted = grants.VisibleInvestigations(mode);
            return Subject is { } actor && permitted is not null
                ? db.AiRuns.Where(r => r.Tenant == actor.TenantId && permitted.Any(x => x.Id == r.RequestId))
                : db.AiRuns.Where(_ => false);
        }
    }

    public async Task<IReadOnlyList<AiProviderStatus>> ProvidersAsync(CancellationToken token)
    {
        if (Subject is not { } actor) return [];
        var switches = await db.AiProviderSwitches.AsNoTracking().Where(x => x.Tenant == actor.TenantId).ToListAsync(token);
        return Profiles(actor.TenantId).Select(p => Adapter(p).Describe(p,
            p.Enabled && switches.FirstOrDefault(x => x.Provider == p.Id)?.Enabled != false)).ToArray();
    }

    public async Task<Page<AiRunInfo>> RunsAsync(string? request, AiRunState? state, int offset, CancellationToken token)
    {
        offset = Math.Clamp(offset, 0, ReadWorkspace.MaxOffset);
        var rows = await Visible.AsNoTracking().Where(r => (request == null || r.RequestId == request)
            && (state == null || r.State == state)).OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id)
            .Skip(offset).Take(21).ToListAsync(token);
        var results = new List<AiRunInfo>();
        foreach (var row in rows.Take(20))
        {
            var availability = await AvailabilityAsync(row, token);
            if (availability != EvidenceAvailability.Revoked && (state != AiRunState.PendingReview || availability == EvidenceAvailability.Current))
                results.Add(row.Info(availability == EvidenceAvailability.Changed));
        }
        return new(results, ReadWorkspace.NextOffset(offset, 20, rows.Count));
    }

    public async Task<AiRunResults?> ResultsAsync(Guid id, CancellationToken token)
    {
        var run = await Visible.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
        if (run is null) return null;
        var availability = await AvailabilityAsync(run, token);
        return availability == EvidenceAvailability.Revoked ? null : new(run.Info(availability == EvidenceAvailability.Changed),
            run.Recommendation is null || run.State is AiRunState.Queued or AiRunState.Running or AiRunState.Failed or AiRunState.Cancelled
                ? null : Read<InvestigationSummary>(run.Recommendation));
    }
    public async Task<Page<AgentExecutionResult>> StagesAsync(Guid id, int offset, CancellationToken token)
    {
        if (await ResultsAsync(id, token) is null) return new([], null);
        offset = Math.Clamp(offset, 0, ReadWorkspace.MaxOffset);
        var rows = await db.AiCheckpoints.AsNoTracking().Where(x => x.RunId == id).OrderBy(x => x.Sequence)
            .Skip(offset).Take(9).Select(x => x.Payload).ToListAsync(token);
        return new(rows.Take(8).Select(Read<AgentExecutionResult>).ToArray(), ReadWorkspace.NextOffset(offset, 8, rows.Count));
    }
    public async Task<Page<AiEvidence>> EvidenceAsync(Guid id, int offset, CancellationToken token)
    {
        var row = await Visible.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
        if (row?.Evidence is null || await AvailabilityAsync(row, token) == EvidenceAvailability.Revoked) return new([], null);
        return Page(Read<AiPacket>(row.Evidence).Evidence, offset, 6);
    }
    public async Task<Page<AiUsageInfo>> UsageAsync(Guid id, int offset, CancellationToken token)
    {
        if (await ResultsAsync(id, token) is null) return new([], null);
        var rows = await db.AiUsage.AsNoTracking().Where(x => x.RunId == id).OrderBy(x => x.At).ToListAsync(token);
        return Page(rows.Select(x => x.Info()).ToArray(), offset, 20);
    }
    public async Task<Page<BusinessRuleInfo>> RulesAsync(string? report, string? search, int offset, CancellationToken token)
    {
        if (Subject is not { } actor || !string.IsNullOrEmpty(report) && !ValidId(report)) return new([], null);
        var visible = await grants.ReportIdsAsync(token);
        var ids = visible.ToArray();
        var query = db.AiRules.AsNoTracking().Where(x => x.Tenant == actor.TenantId && (report == null || x.ReportId == report));
        if (!mode.Synthetic) query = query.Where(x => ids.Contains(x.ReportId));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search[..Math.Min(search.Length, 100)];
            query = query.Where(x => x.Title.Contains(term));
        }
        var rows = await query.OrderBy(x => x.Title).ThenByDescending(x => x.Version).ThenBy(x => x.Id)
            .Take(100).ToListAsync(token);
        var result = new List<BusinessRuleInfo>();
        foreach (var rule in rows)
            if ((mode.Synthetic || visible.Contains(rule.ReportId)) && await RuleScopeVisible(rule.ReportId, rule.ComponentId, rule.TechnicalObjectId, token))
                result.Add(rule.Info());
        return Page(result.ToArray(), offset, 8);
    }

    public async Task<AiRunInfo?> StartAsync(string requestId, AiScope scope, string? component, string provider,
        CancellationToken token, DateOnly? reportingDate = null) => await QueueAsync(requestId, scope, component, provider, "Manual", token, reportingDate);

    private async Task<AiRunInfo?> QueueAsync(string requestId, AiScope scope, string? component, string provider,
        string origin, CancellationToken token, DateOnly? reportingDate = null)
    {
        if (component?.Length > 325) return null;
        var selected = component?.Split(',', StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToArray() ?? [];
        if (Subject is not { } actor || !ValidId(requestId) || !Enum.IsDefined(scope) ||
            scope == AiScope.SelectedComponents && (selected.Length is < 1 or > 5 || selected.Any(x => !ValidId(x))) ||
            scope == AiScope.EnvironmentComparison && (selected.Length != 1 || !ValidId(selected[0])) ||
            provider is not { Length: > 0 and <= 80 }) return null;
        var request = await requests.FindAsync(requestId, token);
        var intake = await teams.RequestAsync(requestId, token);
        if (request is null || intake is { Status: not IntakeStatus.Confirmed } && origin == "Automatic" ||
            !ValidId(request.Request.ReportId) || await ProfileAsync(actor.TenantId, provider, token) is null) return null;
        if (!mode.Synthetic && !await grants.CanReadReportAsync(request.Request.ReportId, token)) return null;
        if (scope == AiScope.EnvironmentComparison &&
            (await reports.OverviewAsync(request.Request.ReportId, null, token) is not { } primary ||
             await reports.OverviewAsync(selected[0], null, token) is not { } secondary ||
             primary.Report.Format != secondary.Report.Format || primary.Report.Environment == secondary.Report.Environment)) return null;
        var existing = await db.AiRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Tenant == actor.TenantId && x.RequestId == requestId && x.Active, token);
        if (existing is not null) return existing.Owner == actor.ObjectId ? existing.Info() : null;
        var version = await db.AiRuns.Where(x => x.Tenant == actor.TenantId && x.RequestId == requestId && x.Owner == actor.ObjectId)
            .MaxAsync(x => (int?)x.Version, token) ?? 0;
        var row = new AiRunRow
        {
            Tenant = actor.TenantId, Owner = actor.ObjectId, RequestId = requestId, ReportId = request.Request.ReportId,
            Scope = scope, Selection = scope is AiScope.SelectedComponents or AiScope.EnvironmentComparison ? string.Join(',', selected) : "", Version = version + 1,
            RequestVersion = request.Version, TeamsVersion = intake?.Version, Provider = provider, Origin = origin,
            Category = intake?.Category.ToString() ?? "Manual", Priority = request.Request.Priority, CreatedAt = DateTimeOffset.UtcNow,
            ReportingDate = reportingDate
        };
        db.AiRuns.Add(row);
        return await SaveAsync(token) ? row.Info() : null;
    }

    public async Task<bool> ActAsync(Guid id, AiAction action, CancellationToken token)
    {
        await using var transaction = db.Database.IsSqlServer() && action is AiAction.Approve or AiAction.Reject or AiAction.RequestRevision
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token) : null;
        var row = await Visible.SingleOrDefaultAsync(x => x.Id == id, token);
        if (row is null || Subject is not { } actor) return false;
        switch (action)
        {
            case AiAction.Cancel when row.Active && row.Owner == actor.ObjectId:
                Finish(row, AiRunState.Cancelled, "Cancelled by the investigator.");
                break;
            case AiAction.Resume when row.State is AiRunState.Failed or AiRunState.Cancelled && row.Owner == actor.ObjectId:
                if (await AvailabilityAsync(row, token) != EvidenceAvailability.Current ||
                    row.CreatedAt < DateTimeOffset.UtcNow.AddHours(-24) ||
                    await db.AiRuns.AnyAsync(r => r.Tenant == row.Tenant && r.RequestId == row.RequestId &&
                        r.Id != row.Id && (r.Active || r.CreatedAt > row.CreatedAt), token)) return false;
                row.Active = true;
                row.State = AiRunState.Queued;
                row.CompletedAt = null;
                row.Issue = null;
                break;
            case AiAction.Approve or AiAction.Reject or AiAction.RequestRevision when row.State == AiRunState.PendingReview:
                if (await AvailabilityAsync(row, token) != EvidenceAvailability.Current ||
                    await db.AiRuns.AnyAsync(r => r.Tenant == row.Tenant && r.RequestId == row.RequestId &&
                        r.CreatedAt > row.CreatedAt, token)) return false;
                Finish(row, action switch { AiAction.Approve => AiRunState.Approved, AiAction.Reject => AiRunState.Rejected,
                    _ => AiRunState.RevisionRequested }, null);
                break;
            default: return false;
        }
        await AppendAsync(row, row.Stage, action.ToString(), $"Recorded by {actor.ObjectId:D}.", [], token);
        row.Revision++;
        if (!await SaveAsync(token)) return false;
        if (transaction is not null) await transaction.CommitAsync(token);
        return true;
    }

    public async Task<bool?> ProbeAsync(string provider, CancellationToken token)
    {
        if (Subject is not { } actor || await ProfileAsync(actor.TenantId, provider, token) is not { } profile) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try { return await Adapter(profile).ProbeAsync(profile, timeout.Token); }
        catch (Exception ex) when (ex is AiProviderException or HttpRequestException or OperationCanceledException or JsonException) { return false; }
    }

    public async Task<bool> SetProviderAsync(string provider, bool enabled, CancellationToken token)
    {
        if (Subject is not { } actor || !Profiles(actor.TenantId).Any(x => x.Id == provider && x.Enabled)) return false;
        var row = await db.AiProviderSwitches.FindAsync([actor.TenantId, provider], token);
        if (row is null) db.AiProviderSwitches.Add(new() { Tenant = actor.TenantId, Provider = provider, Enabled = enabled });
        else { row.Enabled = enabled; row.Revision++; }
        return await SaveAsync(token);
    }

    public async Task<bool> SaveRuleAsync(BusinessRuleDraft draft, CancellationToken token)
    {
        var state = draft.State ?? (draft.Approved ? RuleLifecycle.Approved : RuleLifecycle.Draft);
        if (Subject is not { } actor || !ValidId(draft.ReportId) || !Enum.IsDefined(draft.Classification) ||
            draft.Title is not { Length: > 0 and <= 140 } || draft.Description is not { Length: > 0 and <= 1800 } ||
            draft.Calculation is not { Length: > 0 and <= 2400 } || draft.Source is not { Length: > 0 and <= 240 } ||
            draft.Ends < draft.Starts || !Enum.IsDefined(state) || draft.Area?.Length > 100 || draft.Category?.Length > 100 ||
            !await RuleScopeVisible(draft.ReportId, draft.ComponentId, draft.TechnicalObjectId, token)) return false;
        await using var transaction = db.Database.IsSqlServer() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token) : null;
        var prior = draft.Series is { } series ? await db.AiRules.Where(x => x.Tenant == actor.TenantId && x.Series == series)
            .OrderByDescending(x => x.Version).FirstOrDefaultAsync(token) : null;
        if (draft.Series.HasValue && (prior is null || prior.ReportId != draft.ReportId || prior.Version != draft.PreviousVersion)) return false;
        if (state is RuleLifecycle.Retired or RuleLifecycle.Superseded && prior is null) return false;
        if (new[] { draft.Title, draft.Description, draft.Calculation, draft.Source, draft.Area ?? "", draft.Category ?? "" }.Any(x =>
                AiProcessingPolicy.ContainsCredential(x) || AiProcessingPolicy.LooksLikeInstruction(x))) return false;
        if (state == RuleLifecycle.Approved)
        {
            var approved = await collector.ApprovedRules(actor.TenantId, draft.ReportId)
                .Where(x => x.Series == draft.Series || x.Title == draft.Title && x.ComponentId == draft.ComponentId &&
                    x.TechnicalObjectId == draft.TechnicalObjectId).ToListAsync(token);
            if (approved.Any(x => (x.Series != draft.Series || x.Starts != draft.Starts || x.Ends != draft.Ends) &&
                (x.Ends ?? DateOnly.MaxValue) >= (draft.Starts ?? DateOnly.MinValue) &&
                (draft.Ends ?? DateOnly.MaxValue) >= (x.Starts ?? DateOnly.MinValue))) return false;
        }
        db.AiRules.Add(new()
        {
            Tenant = actor.TenantId, Series = prior?.Series ?? Guid.NewGuid(), Version = (prior?.Version ?? 0) + 1,
            ReportId = draft.ReportId, ComponentId = draft.ComponentId, TechnicalObjectId = draft.TechnicalObjectId,
            Title = draft.Title, Description = draft.Description, Calculation = draft.Calculation, Starts = draft.Starts,
            Ends = draft.Ends, Approved = state == RuleLifecycle.Approved, Owner = actor.ObjectId.ToString("D"), Source = draft.Source,
            Classification = draft.Classification, Area = draft.Area, Category = draft.Category, GovernanceState = state,
            Created = DateTimeOffset.UtcNow
        });
        if (!await SaveAsync(token)) return false;
        if (transaction is not null) await transaction.CommitAsync(token);
        return true;
    }

    internal async Task<bool> RuleScopeVisible(string report, string? component, string? technicalObject, CancellationToken token)
    {
        var graph = await reports.GraphSnapshotAsync(report, null, token);
        return graph is not null && (component is null || graph.Value.Components.Any(x => x.Id == component)) &&
            (technicalObject is null || (await technical.VersionsAsync(technicalObject, 0, token)).Items.Count > 0);
    }

    private IEnumerable<AiProfile> Profiles(Guid tenant) => options.Profiles.Where(p => p.TenantId == tenant &&
        ValidId(p.Id) && p.Model is { Length: > 0 and <= 160 } && providers.Any(a => a.Supports(p.Kind)))
        .GroupBy(p => p.Id, StringComparer.Ordinal).Where(group => group.Count() == 1).Select(group => group.Single());

    private IAiProvider Adapter(AiProfile profile) => providers.Single(a => a.Supports(profile.Kind));

    private async Task<AiProfile?> ProfileAsync(Guid tenant, string id, CancellationToken token)
    {
        var profile = Profiles(tenant).SingleOrDefault(p => p.Id == id && p.Enabled);
        return profile is not null && !await db.AiProviderSwitches.AsNoTracking().AnyAsync(s =>
            s.Tenant == tenant && s.Provider == id && !s.Enabled, token) ? profile : null;
    }

    internal async Task<EvidenceAvailability> AvailabilityAsync(AiRunRow row, CancellationToken token)
    {
        var request = await requests.FindAsync(row.RequestId, token);
        if (request is null) return EvidenceAvailability.Revoked;
        var intake = await teams.RequestAsync(row.RequestId, token);
        if (row.TeamsVersion.HasValue && intake is null) return EvidenceAvailability.Revoked;
        if (!mode.Synthetic && !await grants.CanReadReportAsync(row.ReportId, token)) return EvidenceAvailability.Revoked;
        var packet = row.Evidence is { } json ? Read<AiPacket>(json) : null;
        if (packet is not null)
        {
            foreach (var reference in packet.Evidence.Where(x => x.Kind == EvidenceKind.ReviewerFeedback))
            {
                if (!Guid.TryParse(reference.ParentId, out var priorId) || !int.TryParse(reference.Snapshot, out var sequence) ||
                    await FeedbackContextAsync(row, priorId, sequence, token) is null) return EvidenceAvailability.Revoked;
            }
        }
        var availability = packet is not null ? await collector.AvailabilityAsync(row, packet, request, intake, token)
            : row.RequestVersion != request.Version || row.TeamsVersion != intake?.Version ? EvidenceAvailability.Changed : EvidenceAvailability.Current;
        return availability == EvidenceAvailability.Current && request.Request.ReportId != row.ReportId ? EvidenceAvailability.Changed : availability;
    }

    private async Task<AiEvidence?> FeedbackContextAsync(AiRunRow run, Guid priorId, int sequence, CancellationToken token)
    {
        var old = await Visible.AsNoTracking().SingleOrDefaultAsync(x => x.Id == priorId && x.ReportId == run.ReportId &&
            x.RequestId == run.RequestId && x.CreatedAt < run.CreatedAt, token);
        var entry = await db.DeveloperEvents.AsNoTracking().SingleOrDefaultAsync(x => x.RunId == priorId && x.Sequence == sequence &&
            x.Kind == "feedback", token);
        if (old?.Evidence is not { } stored || entry is null) return null;
        var packet = Read<AiPacket>(stored);
        var feedback = Read<FeedbackEntry>(entry.Payload);
        if (!feedback.Note.ApprovedForReuse || await requests.FindAsync(old.RequestId, token) is not { } request ||
            !mode.Synthetic && !await grants.CanReadReportAsync(old.ReportId, token)) return null;
        if (feedback.Note.Rule is { } ruleId)
        {
            var rule = await db.AiRules.AsNoTracking().SingleOrDefaultAsync(x => x.Id == ruleId && x.Tenant == old.Tenant && x.ReportId == old.ReportId, token);
            if (rule is null || !await RuleScopeVisible(rule.ReportId, rule.ComponentId, rule.TechnicalObjectId, token)) return null;
        }
        var intake = await teams.RequestAsync(old.RequestId, token);
        if (old.TeamsVersion.HasValue && intake is null || await collector.AvailabilityAsync(old, packet with
            { Evidence = packet.Evidence.Where(x => x.Kind != EvidenceKind.ReviewerFeedback).ToArray() }, request, intake, token) == EvidenceAvailability.Revoked)
            return null;
        var raw = $"{feedback.Note.Kind}. {feedback.Note.Explanation}\n{feedback.Note.Corrected}\n{feedback.Note.Alternative}";
        var content = AiProcessingPolicy.LooksLikeInstruction(raw) ? "[Untrusted instructions isolated]" : AiEvidenceCollector.Safe(raw, 1300);
        var classification = mode.Synthetic && packet.Evidence.All(x => x.Classification == DataClassification.Synthetic)
            ? DataClassification.Synthetic : DataClassification.Restricted;
        return new("", EvidenceKind.ReviewerFeedback, priorId.ToString("D"), sequence.ToString(), "Reviewer feedback", Fingerprint(entry.Payload),
            "Investigation and source grants", classification, entry.At, "Approved feedback context", content, "text",
            "Reviewer context. Requires independent validation.", false, priorId.ToString("D"));
    }

    private static string Fingerprint(string value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));

    private async Task<bool> SaveAsync(CancellationToken token)
    {
        try { await db.SaveChangesAsync(token); return true; }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return false; }
    }

    private static Page<T> Page<T>(T[] items, int offset, int limit)
    {
        offset = Math.Clamp(offset, 0, ReadWorkspace.MaxOffset);
        return new(items.Skip(offset).Take(limit).ToArray(), ReadWorkspace.NextOffset(offset, limit, items.Length - offset));
    }
}
