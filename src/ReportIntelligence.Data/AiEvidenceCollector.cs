using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ReportIntelligence.AI;
using ReportIntelligence.Application;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

internal sealed record AiPacket(AiEvidence[] Evidence, ConversationAnalysisResult Conversation, BusinessAnalysisResult Business,
    ReportIdentificationResult Report, ClarificationRequirement[] Clarifications, string[] Limitations, ReportFormat? Format, string? Environment,
    string? ApprovedRuleFingerprint = null);
internal enum EvidenceAvailability { Current, Changed, Revoked }

internal sealed class AiEvidenceCollector(WorkspaceDb db, AiOptions options, WorkspaceMode mode, ReportingEngine reports,
    ITeamsRead teams, ITechnicalRead technical)
{
    public async Task<AiPacket> CollectAsync(AiRunRow run, Investigation request, TeamsRequestItem? intake, CancellationToken token)
    {
        var evidence = new List<AiEvidence>();
        var limitations = new List<string>();
        var clarifications = new List<ClarificationRequirement>();
        var at = DateTimeOffset.UtcNow;
        var sourceKey = intake?.ConversationId.ToString("D") ?? run.RequestId;
        var classification = await ConversationClassification(sourceKey, intake, token);
        var remaining = Math.Clamp(options.MaxEvidenceCharacters, 4000, 60000);
        var calls = Math.Clamp(options.MaxToolCalls, 4, 60);
        Add(EvidenceKind.Request, run.RequestId, request.Version.ToString(), "Request", "Request", request.OriginalMessage,
            "text", classification, true);
        var requestEvidence = evidence[0].Id;
        if (intake is not null)
        {
            var messages = await teams.RequestMessagesAsync(run.RequestId, 0, Math.Min(5, calls / 3), token);
            calls--;
            foreach (var message in messages.Items)
            {
                var detail = await teams.MessageAsync(message.Id, token);
                calls--;
                if (detail is null || detail.Message.Deleted || detail.Versions.Count == 0) continue;
                Add(EvidenceKind.TeamsMessage, message.Id.ToString("D"), detail.Versions.Max(x => x.Version).ToString(),
                    "Conversation message", "Teams message", detail.Message.Text, "text", classification, true);
            }
            if (messages.NextOffset is not null) limitations.Add("Additional conversation messages were outside the evidence budget.");
        }

        var graph = await reports.GraphSnapshotAsync(run.ReportId, null, token);
        calls--;
        var selected = new List<ReportComponent>();
        if (graph is { } scoped)
        {
            var overview = scoped.Overview;
            var reportClass = await ReportClassification(overview.Report, token);
            Add(EvidenceKind.Report, run.ReportId, overview.Snapshot.Id.ToString("D"), overview.Report.Environment,
                overview.Report.Name, overview.Report.Description, "text", reportClass, false, fingerprint: overview.Snapshot.Hash);
            if (run.Scope == AiScope.EnvironmentComparison && calls >= 2 &&
                await reports.OverviewAsync(run.Selection, null, token) is { } other)
            {
                calls--;
                var otherClass = await ReportClassification(other.Report, token);
                Add(EvidenceKind.Report, other.Report.Id, other.Snapshot.Id.ToString("D"), other.Report.Environment,
                    other.Report.Name, other.Report.Description, "text", otherClass, false, fingerprint: other.Snapshot.Hash);
                var diff = await reports.CompareAsync(run.ReportId, overview.Snapshot.Id, other.Report.Id, other.Snapshot.Id, 0, 8, token);
                calls--;
                if (diff is not null)
                {
                    var changes = diff.Changes.Items.Select(x => $"{x.Change} {x.Kind} {x.Name}");
                    Add(EvidenceKind.ReportComparison, other.Report.Id, other.Snapshot.Id.ToString("D"), other.Report.Environment,
                        "Environment comparison", string.Join('\n', changes), "text", (DataClassification)Math.Max((int)reportClass, (int)otherClass), false);
                    limitations.AddRange(diff.Limitations.Take(3));
                }
            }
            var names = RelevantTerms(request.OriginalMessage);
            selected.AddRange(scoped.Components
                .Where(x => Includes(run, x))
                .OrderByDescending(x => (Selected(run, x.Id) ? 100 : 0) + names.Count(term =>
                         x.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) * 3 +
                         (x.Kind is "Expression" or "Measure" or "Query" or "TablixGroup" ? 3 : x.Kind is "Dataset" or "Parameter" ? 2 : 0))
                .ThenBy(x => x.Location, StringComparer.Ordinal).Take(32));
            var ids = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var component in selected)
            {
                if (remaining < 180) break;
                Add(EvidenceKind.ReportComponent, component.Id, overview.Snapshot.Id.ToString("D"), component.Location,
                    component.Name, component.Definition, component.Language.ToLowerInvariant(), reportClass, true, component.ParentId,
                    source: Path.GetFileName(component.Source));
                ids[component.Id] = evidence[^1].Id;
            }
            foreach (var edge in scoped.Dependencies.Where(x => ids.ContainsKey(x.From) &&
                         (x.To is null || ids.ContainsKey(x.To))).Take(12))
            {
                if (remaining < 180) break;
                Add(EvidenceKind.Dependency, edge.From, overview.Snapshot.Id.ToString("D"), edge.Relationship, edge.Reference,
                    $"{ids[edge.From]} -> {(edge.To is null ? "unresolved" : ids[edge.To])}. Verified: {edge.Verified}. {edge.Evidence}",
                    "text", reportClass, false);
            }
            limitations.AddRange(overview.Limitations.Take(8).Select(AiProcessingPolicy.Redact));
        }
        else limitations.Add("An authorized report inspection snapshot is required for source-specific proposals.");

        await TechnicalEvidenceAsync();
        var ruleFingerprint = "";
        {
            var applicable = await ApplicableRules(run, evidence, token);
            ruleFingerprint = RuleFingerprint(applicable);
            var text = request.OriginalMessage;
            var dateRequired = intake?.EffectiveDates.Count > 0 || text.Contains("RCI", StringComparison.OrdinalIgnoreCase) &&
                text.Contains("HOA", StringComparison.OrdinalIgnoreCase);
            var proposedDates = applicable.Where(x => x.Starts.HasValue).Select(x => x.Starts!.Value).Distinct().ToArray();
            DateOnly? date = intake?.ResolvedEffectiveDate;
            if (date is null && dateRequired && proposedDates.Length == 1 && (intake?.EffectiveDates.Count is not > 0 ||
                intake.EffectiveDates.Count == 1 && intake.EffectiveDates[0] == proposedDates[0].ToString("yyyy-MM-dd"))) date = proposedDates[0];
            if (dateRequired && (date is null || proposedDates.Length > 0 && !proposedDates.Contains(date.Value)))
                clarifications.Add(new("Which effective date is approved, and how should records before that date be handled?", [requestEvidence]));
            if (intake is { ExpectedBehavior: null, Status: IntakeStatus.NeedsClarification })
                clarifications.Add(new("What result should the report return for the supplied filters and parameters?", [requestEvidence]));
            if (intake is { Category: RequestCategory.BusinessRuleChange, ExpectedBehavior: null } && applicable.Length == 0 && !dateRequired)
                clarifications.Add(new("Which approved calculation should replace the existing rule?", [requestEvidence]));
            if (intake is { Category: RequestCategory.SqlIssue, ExpectedBehavior: null } && applicable.Length == 0 &&
                evidence.Any(x => x.Kind == EvidenceKind.DatabaseObject))
                clarifications.Add(new("Which business calculation is approved, and what example results should the SQL preserve or change?", [requestEvidence]));
            var period = run.ReportingDate ?? date;
            if (period is null && applicable.GroupBy(x => x.Series).Any(x => x.Count() > 1) ||
                period is not null && applicable.Length > 0 && applicable.All(x => (x.Starts is not null && x.Starts > period) ||
                    (x.Ends is not null && x.Ends < period)))
                clarifications.Add(new("Which reporting period and approved rule version apply to this request?", [requestEvidence]));
            foreach (var rule in applicable.Where(x => period is null || (x.Starts is null || x.Starts <= period) && (x.Ends is null || x.Ends >= period)))
            {
                if (remaining < 180) break;
                Add(EvidenceKind.BusinessRule, rule.Id.ToString("D"), rule.Version.ToString(), rule.ReportId, rule.Title,
                    $"{rule.Description}\n{rule.Calculation}\nEffective: {rule.Starts:yyyy-MM-dd} through {rule.Ends:yyyy-MM-dd}.",
                    "text", rule.Classification, true);
            }
            return Packet(date, dateRequired);
        }

        AiPacket Packet(DateOnly? date, bool preserve) => new(evidence.ToArray(), new(intake?.Language ?? "und",
                intake?.Category.ToString() ?? "Manual", Safe(intake?.CurrentBehavior ?? request.OriginalMessage, 800),
                intake?.ExpectedBehavior is { } expected ? Safe(expected, 800) : null, intake?.Confidence ?? 0,
                evidence.Where(x => x.Kind is EvidenceKind.Request or EvidenceKind.TeamsMessage).Select(x => x.Id).ToArray()),
            new(evidence.Where(x => x.Kind == EvidenceKind.BusinessRule).Select(x => x.Id).ToArray(), date,
                date is { } effective && preserve ? [$"Keep existing results before {effective:yyyy-MM-dd}.", $"Verify the approved calculation on and after {effective:yyyy-MM-dd}."] : [],
                preserve),
            new(run.ReportId, intake?.Candidates.Select(x => x.Id).Take(8).ToArray() ?? [],
                graph?.Overview.Snapshot.Id.ToString("D"), evidence.Where(x => x.Kind == EvidenceKind.ReportComponent).Select(x => x.ResourceId).ToArray()),
            clarifications.ToArray(), limitations.Take(12).ToArray(), graph?.Overview.Report.Format, graph?.Overview.Report.Environment, ruleFingerprint);

        async Task TechnicalEvidenceAsync()
        {
            if (calls < 3 || run.Scope is not (AiScope.Complete or AiScope.Sql or AiScope.Dependencies or AiScope.SelectedComponents)) return;
            var linked = await technical.RequestAsync(run.RequestId, 0, token);
            calls--;
            if (linked is null) return;
            foreach (var node in linked.Evidence.Items.Where(n => run.Scope != AiScope.SelectedComponents || Selected(run, n.Id)).Take(5))
            {
                if (calls < 2 || remaining < 180) break;
                var current = await db.TechnicalResources.AsNoTracking().Where(x => x.Id == node.Id).Select(x => x.Current).SingleOrDefaultAsync(token);
                if (current is not { } id) continue;
                var definition = await technical.DefinitionAsync(node.Id, id, 0, 0, token);
                calls--;
                if (definition is null) continue;
                var kind = await db.TechnicalSources.AsNoTracking().Where(x => x.Id == node.SourceId).Select(x => x.Kind).SingleAsync(token);
                var repository = kind is not (TechnicalKind.SqlServer or TechnicalKind.Oracle or TechnicalKind.SyntheticDatabase);
                var language = repository ? ExtensionLanguage(node.Name) : kind == TechnicalKind.Oracle ||
                    node.Kind.StartsWith("PACKAGE", StringComparison.OrdinalIgnoreCase) ? "plsql" : "sql";
                var dataClass = Classify(node.SourceId.ToString("D"), mode.Synthetic && kind == TechnicalKind.SyntheticDatabase);
                Add(repository ? EvidenceKind.RepositoryFile : EvidenceKind.DatabaseObject, node.Id, id.ToString("D"), node.Scope, node.Name,
                    definition.Code ?? "", language, dataClass, definition.Code is not null && definition.NextOffset is null, fingerprint: definition.Version.Hash);
                foreach (var reverse in new[] { false, true })
                {
                    if (calls < 1 || remaining < 180) break;
                    var paths = await technical.GraphAsync(node.Id, id, reverse, node.Environment, reverse ? "Report" : null, null, 0, token);
                    calls--;
                    foreach (var path in paths.Paths.Items.Where(x => !x.Node.Id.StartsWith("request~", StringComparison.Ordinal)).Take(4))
                    {
                        if (remaining < 180) break;
                        var endpointClass = path.Node.ReportId is { } reportId &&
                            await reports.OverviewAsync(reportId, path.Node.VersionId, token) is { } consumer
                            ? await ReportClassification(consumer.Report, token)
                            : path.Node.SourceId == node.SourceId || path.Node.Id.Length == 0 ? dataClass : Classify(path.Node.SourceId.ToString("D"), false);
                        var pathClass = (DataClassification)Math.Max((int)dataClass, (int)endpointClass);
                        Add(reverse ? EvidenceKind.Impact : EvidenceKind.Dependency, node.Id, id.ToString("D"), node.Environment,
                            path.Node.Name, string.Join("; ", path.Edges.Select(x => $"{x.Type}: {x.Resolution} ({x.Confidence:P0})")),
                            "text", pathClass, false, parent: path.Node.Id, fingerprint: PathFingerprint(path));
                    }
                    if (paths.Incomplete || paths.Paths.Items.Count > 4) limitations.Add("Technical dependency or impact coverage is incomplete.");
                }
            }
        }

        void Add(EvidenceKind kind, string id, string snapshot, string location, string name, string content, string language,
            DataClassification dataClass, bool full, string? parent = null, string? fingerprint = null, string? source = null)
        {
            var safe = AiProcessingPolicy.Redact(content);
            var instruction = AiProcessingPolicy.LooksLikeInstruction(safe);
            var size = Math.Min(remaining, 3800);
            var excerpt = instruction ? "[Untrusted instructions isolated]" : Cut(safe, size);
            var complete = full && !instruction && excerpt == content && excerpt.Length > 0;
            remaining -= Math.Min(remaining, excerpt.Length + 120);
            var limitation = instruction ? "Potential embedded instructions isolated." : excerpt != content ? "Excerpt limited or redacted." :
                full ? "" : "Read-only metadata or partial definition.";
            evidence.Add(new("E" + (evidence.Count + 1), kind, id, snapshot, Safe(location, 500), fingerprint ?? Hash(content),
                kind.ToString(), dataClass, at, Safe(name, 140), excerpt, language, limitation, complete, parent)
                { SourceReference = source is null ? null : Safe(source, 180) });
        }
    }

    public async Task<EvidenceAvailability> AvailabilityAsync(AiRunRow run, AiPacket packet, Investigation request,
        TeamsRequestItem? intake, CancellationToken token)
    {
        var changed = run.RequestVersion != request.Version || run.TeamsVersion != intake?.Version;
        var requestClass = await ConversationClassification(intake?.ConversationId.ToString("D") ?? run.RequestId, intake, token);
        changed |= packet.Evidence.Any(x => x.Kind is EvidenceKind.Request or EvidenceKind.TeamsMessage && x.Classification != requestClass);
        if (packet.Report.Snapshot is { } pinned && Guid.TryParse(pinned, out var snapshot))
        {
            var report = await reports.GraphSnapshotAsync(run.ReportId, snapshot, token);
            if (report is null) return EvidenceAvailability.Revoked;
            var visible = report.Value.Components.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            if (packet.Evidence.Any(x => x.Kind == EvidenceKind.ReportComponent && !visible.Contains(x.ResourceId))) return EvidenceAvailability.Revoked;
            var current = report.Value.Overview.Report.Current;
            var reportClassification = await ReportClassification(report.Value.Overview.Report, token);
            changed |= current is null || current.Id != snapshot || current.Hash != report.Value.Overview.Snapshot.Hash ||
                packet.Evidence.Any(x => (x.Kind == EvidenceKind.ReportComponent || x.Kind == EvidenceKind.Report && x.ResourceId == run.ReportId) &&
                    x.Classification != reportClassification);
            if (run.Scope == AiScope.EnvironmentComparison && packet.Evidence.FirstOrDefault(x => x.Kind == EvidenceKind.Report &&
                    x.ResourceId != run.ReportId) is { } other && Guid.TryParse(other.Snapshot, out var comparison))
            {
                var second = await reports.OverviewAsync(other.ResourceId, comparison, token);
                if (second is null) return EvidenceAvailability.Revoked;
                changed |= second.Report.Current?.Id != comparison || await ReportClassification(second.Report, token) != other.Classification;
                var diff = await reports.CompareAsync(run.ReportId, snapshot, other.ResourceId, comparison, 0, 8, token);
                if (diff is null) return EvidenceAvailability.Revoked;
                var hash = Hash(string.Join('\n', diff.Changes.Items.Select(x => $"{x.Change} {x.Kind} {x.Name}")));
                if (packet.Evidence.Any(x => x.Kind == EvidenceKind.ReportComparison && x.Fingerprint != hash)) return EvidenceAvailability.Revoked;
            }
        }
        var pathsByRoot = new Dictionary<(string Id, Guid Version, bool Reverse), TechnicalGraph>();
        foreach (var item in packet.Evidence)
        {
            if (item.Kind == EvidenceKind.TeamsMessage && Guid.TryParse(item.ResourceId, out var message))
            {
                var detail = await teams.MessageAsync(message, token);
                if (detail is null || detail.Message.Deleted) return EvidenceAvailability.Revoked;
                changed |= detail.Versions.Max(x => x.Version).ToString() != item.Snapshot;
            }
            if (item.Kind is EvidenceKind.DatabaseObject or EvidenceKind.RepositoryFile && Guid.TryParse(item.Snapshot, out var version))
            {
                var definition = await technical.DefinitionAsync(item.ResourceId, version, 0, 0, token);
                if (definition is null) return EvidenceAvailability.Revoked;
                var current = await db.TechnicalResources.AsNoTracking().Where(x => x.Id == item.ResourceId).Select(x => x.Current).SingleOrDefaultAsync(token);
                var source = await db.TechnicalSources.AsNoTracking().SingleAsync(x => x.Id == definition.Object.SourceId, token);
                changed |= current != version || item.Classification != Classify(source.Id.ToString("D"), mode.Synthetic && source.Kind == TechnicalKind.SyntheticDatabase);
            }
            if (item.Kind is EvidenceKind.Dependency or EvidenceKind.Impact && item.ParentId is { } endpoint && Guid.TryParse(item.Snapshot, out var rootVersion))
            {
                var key = (item.ResourceId, rootVersion, item.Kind == EvidenceKind.Impact);
                if (!pathsByRoot.TryGetValue(key, out var paths))
                {
                    paths = await technical.GraphAsync(item.ResourceId, rootVersion, key.Item3, item.Location, key.Item3 ? "Report" : null, null, 0, token);
                    pathsByRoot.Add(key, paths);
                }
                if (!paths.Paths.Items.Any(x => x.Node.Id == endpoint)) return EvidenceAvailability.Revoked;
                changed |= !paths.Paths.Items.Any(x => x.Node.Id == endpoint && item.Fingerprint == PathFingerprint(x));
            }
            if (item.Kind == EvidenceKind.BusinessRule && Guid.TryParse(item.ResourceId, out var rule))
                changed |= !await ApprovedRules(run.Tenant, run.ReportId).AnyAsync(x => x.Id == rule, token);
        }
        if (packet.ApprovedRuleFingerprint is { } ruleFingerprint)
            changed |= ruleFingerprint != RuleFingerprint(await ApplicableRules(run, packet.Evidence, token));
        return changed ? EvidenceAvailability.Changed : EvidenceAvailability.Current;
    }

    internal IQueryable<AiRuleRow> ApprovedRules(Guid tenant, string report) => db.AiRules.AsNoTracking().Where(x =>
        x.Tenant == tenant && x.ReportId == report && x.Approved &&
        !db.AiRules.Any(newer => newer.Tenant == tenant && newer.Series == x.Series && newer.Version > x.Version &&
            (newer.Approved && newer.Starts == x.Starts && newer.Ends == x.Ends ||
                (newer.GovernanceState == RuleLifecycle.Retired || newer.GovernanceState == RuleLifecycle.Superseded) &&
                (newer.Starts == null || x.Ends == null || newer.Starts <= x.Ends))));

    private async Task<AiRuleRow[]> ApplicableRules(AiRunRow run, IEnumerable<AiEvidence> evidence, CancellationToken token)
    {
        var components = evidence.Where(x => x.Kind == EvidenceKind.ReportComponent).Select(x => x.ResourceId).ToArray();
        var objects = evidence.Where(x => x.Kind == EvidenceKind.DatabaseObject).Select(x => x.ResourceId).ToArray();
        return await ApprovedRules(run.Tenant, run.ReportId).Where(r => (r.ComponentId == null || components.Contains(r.ComponentId)) &&
            (r.TechnicalObjectId == null || objects.Contains(r.TechnicalObjectId))).OrderBy(x => x.Id).Take(15).ToArrayAsync(token);
    }

    private static string RuleFingerprint(IEnumerable<AiRuleRow> rules) => Hash(string.Join(',', rules.Select(x => x.Id)));

    private async Task<DataClassification> ReportClassification(RegisteredReport report, CancellationToken token) =>
        Classify(report.SourceId.ToString("D"), mode.Synthetic && await db.ReportSources.AnyAsync(x =>
            x.Id == report.SourceId && x.RootId == "synthetic", token));

    private async Task<DataClassification> ConversationClassification(string key, TeamsRequestItem? intake, CancellationToken token) =>
        Classify(key, mode.Synthetic && (intake is null || await db.TeamsConversations.AnyAsync(c => c.Id == intake.ConversationId &&
            db.TeamsConnections.Any(a => a.Id == c.ConnectionId && a.Kind == TeamsConnectionKind.Demo), token)));

    internal DataClassification Classify(string key, bool synthetic) => options.SourceClassifications.TryGetValue(key, out var classification)
        ? classification : synthetic ? DataClassification.Synthetic : DataClassification.Restricted;
    internal static string Safe(string value, int max) => Cut(AiProcessingPolicy.Redact(value), max);
    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
    private static string Hash(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    private static string PathFingerprint(DependencyPath path) => Hash(path.Node.Id + "\n" + path.Node.VersionId + "\n" +
        string.Join('\n', path.Edges.Select(x => $"{x.From}>{x.To}:{x.Version}:{x.Type}:{x.Resolution}")));
    private static string[] RelevantTerms(string request) => request.Split([' ', ',', '.', '\n', '\r', '?'], StringSplitOptions.RemoveEmptyEntries)
        .Where(x => x.Length is > 3 and < 40).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToArray();
    private static string ExtensionLanguage(string name) => Path.GetExtension(name).ToLowerInvariant() switch
        { ".sql" => "sql", ".pls" or ".pks" or ".pkb" => "plsql", ".dax" => "dax", ".cs" => "csharp", ".xml" or ".rdl" => "xml",
            ".tmdl" => "tmdl", ".m" => "m", ".json" => "json", _ => "text" };
    private static bool Includes(AiRunRow run, ReportComponent c) => run.Scope switch
    {
        AiScope.Complete or AiScope.Dependencies => true,
        AiScope.Dax => c.Language.Equals("dax", StringComparison.OrdinalIgnoreCase),
        AiScope.PowerQuery => c.Language.Equals("m", StringComparison.OrdinalIgnoreCase),
        AiScope.Sql => c.Language.Equals("sql", StringComparison.OrdinalIgnoreCase),
        AiScope.SsrsExpression => c.Language.Equals("vb", StringComparison.OrdinalIgnoreCase) || c.Kind is "TablixGroup" or "Dataset" or "Parameter",
        AiScope.Layout => c.Language is "xml" or "json" || c.Kind is "Page" or "Visual" or "Tablix",
        AiScope.SelectedComponents => Selected(run, c.Id) || c.Kind == "TablixGroup",
        _ => false
    };

    private static bool Selected(AiRunRow run, string id) => run.Selection.Split(',').Contains(id, StringComparer.Ordinal);
}
