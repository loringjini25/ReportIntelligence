using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Application;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

public sealed class RequestIntake(WorkspaceDb db, TeamsReads reads, IRequestClassificationService classifier,
    IReportMatcher matcher, IReportCatalog catalog, WorkspaceMode mode, IReportAccess access, TimeProvider clock, IReportingRead reporting,
    TechnicalEngine technical)
{
    internal async Task<int> ClassifyAsync(TeamsConversation conversation, IReadOnlyList<TeamsMessage> changed, CancellationToken token)
    {
        if (changed.Count == 0) return 0;
        var messageIds = changed.Select(x => x.Id).ToArray();
        var parents = changed.Select(x => x.ParentId).OfType<string>().Distinct().ToArray();
        var parentMessages = await db.TeamsMessages.Where(x => x.ConversationId == conversation.Id
            && parents.Contains(x.SourceKey)).ToDictionaryAsync(x => x.SourceKey, x => x.Id, token);
        var related = messageIds.Concat(parentMessages.Values).ToArray();
        var links = await db.ChangeRequestMessages.Where(x => related.Contains(x.MessageId)
            && db.TeamsRequestDetails.Any(r => r.InvestigationId == x.InvestigationId && r.ConversationId == conversation.Id
                && r.Intake != IntakeStatus.Merged)).ToListAsync(token);
        var requestIds = links.Select(x => x.InvestigationId).Distinct().ToArray();
        var rows = await db.TeamsRequestDetails.Where(x => requestIds.Contains(x.InvestigationId)).ToDictionaryAsync(x => x.InvestigationId, token);
        var alreadyInvestigated = await db.Investigations.Where(x => requestIds.Contains(x.Id) && x.Proposed != null)
            .ToDictionaryAsync(x => x.Id, token);
        var roots = changed.Where(x => x.ParentId == null).ToDictionary(x => x.SourceKey, x => x.Id);
        foreach (var root in parentMessages) roots.TryAdd(root.Key, root.Value);
        var byMessage = links.GroupBy(x => x.MessageId).ToDictionary(x => x.Key, x => x.First().InvestigationId);
        var added = 0;

        foreach (var message in changed)
        {
            var prior = byMessage.GetValueOrDefault(message.Id);
            var parent = message.ParentId is { } key && roots.TryGetValue(key, out var rootId) ? byMessage.GetValueOrDefault(rootId) : null;
            var rough = classifier.Classify(new(message.Text, message.ParentId is not null, [message.Id.ToString()]));
            var clarifies = rough.Category == RequestCategory.Clarification;
            var target = prior ?? (clarifies ? parent : null);
            if (target is not null && rows.TryGetValue(target, out var existing))
            {
                if (prior is null)
                {
                    db.ChangeRequestMessages.Add(new() { InvestigationId = target, MessageId = message.Id });
                    byMessage[message.Id] = target;
                }
                var priorDates = TeamsReads.Values<string>(existing.DatesJson);
                var result = classifier.Classify(new(message.Text, message.ParentId is not null, [message.Id.ToString()], priorDates));
                AddClassification(target, message, result);
                existing.LastClarification = existing.LastClarification > message.Modified ? existing.LastClarification : message.Modified;
                existing.InvestigationOutdated = true;
                existing.Version++;
                if (alreadyInvestigated.TryGetValue(target, out var investigation)) investigation.Version++;
                existing.DatesJson = JsonSerializer.Serialize(priorDates.Concat(result.EffectiveDates).Distinct().Take(8));
                if (result.Conflicting || message.Deleted is not null)
                {
                    if (result.Conflicting) existing.ResolvedEffectiveDate = null;
                    if (existing.Intake != IntakeStatus.Rejected) existing.Intake = IntakeStatus.NeedsClarification;
                    existing.MissingInformation = result.Conflicting ? "Conflicting effective dates need human review." : "A linked source was deleted.";
                }
                else if (HasNewRequiredDate(existing.MissingInformation, result))
                {
                    existing.MissingInformation = "Verify the stated effective date and confirm the report mapping.";
                }
                db.RequestClarifications.Add(new()
                {
                    InvestigationId = target, MessageId = message.Id, MessageVersion = message.Version,
                    Created = message.Modified, Conflict = result.Conflicting,
                    Text = message.Deleted is null ? message.Text : "Source message deleted"
                });
                continue;
            }

            if (message.Deleted is not null || rough.Category is RequestCategory.GeneralQuestion
                or RequestCategory.NoDevelopmentAction or RequestCategory.Clarification)
                continue;

            var technicalMatch = await technical.MatchAsync(message.Text, token);
            var candidates = matcher.Match(message.Text, conversation.Name)
                .Concat(technicalMatch.Candidates.GroupBy(x => x.ReportId).Select(x => new ReportCandidate(x.Key, x.First().ReportName,
                    x.First().Format, ["Authorized inspected dependency matches the request."])))
                .DistinctBy(x => x.Id).Take(12).ToList();
            var needsDate = rough.Category == RequestCategory.BusinessRuleChange && rough.EffectiveDates.Count == 0;
            var missing = candidates.Count switch
            {
                0 => "Identify the affected report.",
                > 1 => "Confirm which of the candidate reports is affected.",
                _ when needsDate => "Confirm the effective date.",
                _ => ""
            };
            var id = $"T-{message.Id:N}";
            foreach (var node in technicalMatch.Evidence)
                db.RequestTechnicalEvidence.Add(new() { RequestId = id, SnapshotId = node.VersionId!.Value });
            foreach (var candidate in technicalMatch.Candidates.DistinctBy(x => (x.ReportVersion, x.ComponentId)))
                db.RequestComponentAssociations.Add(new()
                {
                    RequestId = id, ReportId = candidate.ReportId, SnapshotId = candidate.ReportVersion,
                    ComponentId = candidate.ComponentId, Reason = "Inspected report dependency leads to a named technical object."
                });
            var reportId = candidates.Count == 1 ? candidates[0].Id : "";
            Guid? sourceSnapshot = null;
            foreach (var candidate in candidates)
            {
                var registered = await db.RegisteredReports.FindAsync([candidate.Id], token);
                if (registered?.CurrentSnapshotId is not { } snapshotId) continue;
                if (!mode.Synthetic && !await access.CanReadReportAsync(candidate.Id, token)) continue;
                if (await reporting.OverviewAsync(candidate.Id, snapshotId, token) is null) continue;
                for (var offset = 0; offset < 500; offset += 10)
                {
                    var components = await reporting.ComponentsAsync(candidate.Id, snapshotId, null, null, offset, 10, token);
                    foreach (var component in components.Items.Where(x => x.Name.Length >= 3 && message.Text.Contains(x.Name, StringComparison.OrdinalIgnoreCase)))
                        db.RequestComponentAssociations.Add(new() { RequestId = id, ReportId = candidate.Id, SnapshotId = snapshotId,
                            ComponentId = component.Id, Reason = "Component name appears in the Teams request; technical behavior remains unverified." });
                    if (components.NextOffset is null) break;
                }
                if (candidate.Id == reportId) sourceSnapshot = snapshotId;
            }
            db.Investigations.Add(new()
            {
                Id = id, Title = Bound(message.Text, 150), OriginalMessage = message.Text, ReportId = reportId, SourceSnapshotId = sourceSnapshot,
                Priority = rough.Category is RequestCategory.IncorrectCalculation or RequestCategory.DaxIssue or RequestCategory.ReportExecutionIssue ? 1 : 2,
                Status = missing.Length == 0 ? ReviewStatus.Pending : ReviewStatus.NeedsClarification,
                Finding = "Teams intake awaiting investigation. Review the linked source messages and reporting evidence.",
                Risk = "Source statements and candidate mappings require human verification.",
                Validation = "Confirm the reported behavior and affected component with the requester."
            });
            var details = new TeamsRequestMetadata
            {
                InvestigationId = id, ConversationId = conversation.Id, OriginMessageId = message.Id, Reported = message.Created,
                Intake = missing.Length == 0 ? IntakeStatus.New : IntakeStatus.NeedsClarification, MissingInformation = missing,
                CandidateJson = JsonSerializer.Serialize(candidates), DatesJson = JsonSerializer.Serialize(rough.EffectiveDates),
                ExpectedBehavior = RequestFields.Expected(message.Text)
            };
            db.TeamsRequestDetails.Add(details);
            db.ChangeRequestMessages.Add(new() { InvestigationId = id, MessageId = message.Id });
            AddClassification(id, message, rough);
            rows[id] = details;
            byMessage[message.Id] = id;
            added++;
        }
        return added;

        static bool HasNewRequiredDate(string missing, RequestClassification result) =>
            missing == "Confirm the effective date." && result.EffectiveDates.Count > 0;
    }

    public async Task<bool> UpdateAsync(string id, int version, IntakeAction action, RequestCategory? category,
        string? report, string? mergeInto, DateOnly? effectiveDate, CancellationToken token)
    {
        if (!Enum.IsDefined(action) || category is { } value && !Enum.IsDefined(value)) return false;
        var item = await reads.VisibleRequests().AsTracking().SingleOrDefaultAsync(x => x.InvestigationId == id, token);
        if (item is null || item.Version != version || item.Intake == IntakeStatus.Merged) return false;
        var row = await db.Investigations.FindAsync([id], token);
        if (row is null) return false;
        if (report is { Length: > 0 })
        {
            if (report.Length > 64 || !catalog.Reports.Any(x => x.Report.Id == report)
                || !mode.Synthetic && !await access.CanReadReportAsync(report, token)) return false;
            if (row.ReportId != report) item.InvestigationOutdated = true;
            row.ReportId = report;
        }

        if (effectiveDate is { } date) item.ResolvedEffectiveDate = date;

        if (action == IntakeAction.Merge)
        {
            var merged = await reads.VisibleRequests().AsTracking().SingleOrDefaultAsync(x => x.InvestigationId == mergeInto
                && x.ConversationId == item.ConversationId && x.InvestigationId != id && x.Intake != IntakeStatus.Merged
                && x.Intake != IntakeStatus.Rejected, token);
            if (merged is null) return false;
            var evidence = await db.ChangeRequestMessages.Where(x => x.InvestigationId == id
                && !db.ChangeRequestMessages.Any(y => y.InvestigationId == mergeInto && y.MessageId == x.MessageId)).ToListAsync(token);
            db.ChangeRequestMessages.AddRange(evidence.Select(x => new ChangeRequestMessage
                { InvestigationId = merged.InvestigationId, MessageId = x.MessageId }));
            merged.Version++;
            merged.InvestigationOutdated = true;
            item.Intake = IntakeStatus.Merged;
            item.MergedInto = merged.InvestigationId;
        }
        else if (action == IntakeAction.Confirm)
        {
            if (row.ReportId.Length == 0 || !mode.Synthetic && !await access.CanReadReportAsync(row.ReportId, token)) return false;
            if (item.ResolvedEffectiveDate is null && (item.MissingInformation.Contains("effective date", StringComparison.OrdinalIgnoreCase)
                || item.MissingInformation.Contains("stated effective date", StringComparison.OrdinalIgnoreCase))) return false;
            item.Intake = IntakeStatus.Confirmed;
            item.MissingInformation = "";
        }
        else if (action == IntakeAction.Reject)
        {
            item.Intake = IntakeStatus.Rejected;
        }

        if (category is { } corrected)
        {
            var message = await db.TeamsMessages.FindAsync([item.OriginMessageId], token);
            if (message is null) return false;
            AddClassification(id, message, new(corrected, 1m, "Human correction", "und", [message.Id.ToString()], [], false));
            item.InvestigationOutdated = true;
        }
        item.Version++;
        row.Version++;
        if (row.Proposed is null && row.Status is ReviewStatus.Pending or ReviewStatus.NeedsClarification)
            row.Status = item.Intake == IntakeStatus.NeedsClarification ? ReviewStatus.NeedsClarification : ReviewStatus.Pending;
        try { await db.SaveChangesAsync(token); return true; }
        catch (DbUpdateConcurrencyException) { return false; }
    }

    private void AddClassification(string id, TeamsMessage message, RequestClassification result) =>
        db.RequestClassificationResults.Add(new()
        {
            InvestigationId = id, MessageId = message.Id, MessageVersion = message.Version, ClassifiedAt = clock.GetUtcNow(),
            Category = result.Category, Confidence = result.Confidence, Producer = result.Producer, Language = result.Language,
            EvidenceJson = JsonSerializer.Serialize(result.Evidence)
        });

    private static string Bound(string text, int size) => text[..Math.Min(size, text.Length)];
}
