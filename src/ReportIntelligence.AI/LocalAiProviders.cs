using System.Text.Json;
using System.Text.RegularExpressions;
using ReportIntelligence.Core;

namespace ReportIntelligence.AI;

public sealed partial class LocalAiProviders : IAiProvider
{
    public bool Supports(AiProviderKind kind) => kind is AiProviderKind.Deterministic or AiProviderKind.Mock;
    public AiProviderStatus Describe(AiProfile p, bool enabled) => new(p.Id, p.Name, p.Kind, p.Model, enabled, true,
        "Local typed response", false, false, false, false, false, true, p.InputLimit, p.OutputLimit, null);
    public Task<bool?> ProbeAsync(AiProfile profile, CancellationToken token) => Task.FromResult<bool?>(null);
    public Task<AiProviderResponse> ExecuteAsync(AiProfile profile, AiInvocation request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var source = request.Evidence.FirstOrDefault(x => x.Kind is EvidenceKind.Request or EvidenceKind.TeamsMessage);
        var rule = request.Evidence.FirstOrDefault(x => x.Kind == EvidenceKind.BusinessRule);
        var findings = new List<TechnicalFinding>();
        var changes = new List<ModelChange>();
        var risks = new List<RegressionRisk>();
        var validation = new List<ValidationScenario>();
        var causes = new List<RootCauseAssessment>();
        var dependencies = request.Evidence.Where(x => x.Kind is EvidenceKind.Dependency or EvidenceKind.Impact).ToArray();
        if (request.Evidence.FirstOrDefault(x => x.Kind == EvidenceKind.ReportComparison) is { } comparison)
            findings.Add(new("EnvironmentComparison", comparison.Content.Length == 0 ? "No differences in the bounded comparison." :
                "The captured report environments differ in the components listed in the comparison evidence.",
                FindingStatus.SupportedStaticFinding, [comparison.Id], 1m));
        foreach (var target in request.Evidence.Where(x => x.Complete && x.Kind == EvidenceKind.ReportComponent).Take(20))
        {
            if (source is null) break;
            var calendarWeek = request.Evidence.FirstOrDefault(x => x.Kind == EvidenceKind.ReportComponent && x.Name == "Week" &&
                x.SourceReference == "Calendar.tmdl");
            if (target.Language == "dax" && target.Name == "Prior Year Revenue" && calendarWeek is not null &&
                source.Content.Contains("week", StringComparison.OrdinalIgnoreCase) && target.Content.Contains("ALL('Calendar')", StringComparison.OrdinalIgnoreCase))
            {
                var finding = new TechnicalFinding("WeekContext", "The previous-year measure removes all Calendar filters before applying a year. The inspected calendar supplies a week key.",
                    FindingStatus.SupportedStaticFinding, [target.Id, calendarWeek.Id], .9m);
                var replacement = """
                    SUMX(
                        SUMMARIZE('Calendar', 'Calendar'[Year], 'Calendar'[Week]),
                        VAR CurrentYear = 'Calendar'[Year]
                        VAR CurrentWeek = 'Calendar'[Week]
                        RETURN CALCULATE([Revenue], REMOVEFILTERS('Calendar'),
                            'Calendar'[Year] = CurrentYear - 1, 'Calendar'[Week] = CurrentWeek)
                    )
                    """;
                findings.Add(finding);
                causes.Add(new(finding.Id, "Clearing the week key may cause each weekly row to show the full comparison year.", finding.EvidenceIds));
                risks.Add(new("Confirm calendar week alignment and how to handle week 53 and partial weeks.", finding.EvidenceIds));
                foreach (var (check, expected) in new[] { ("Filter different weeks in one displayed year.", "Each row uses its corresponding prior-year week."),
                             ("Select weeks spanning two years.", "Each week uses the comparison year relative to that row."),
                             ("Verify month subtotals and grand totals.", "Each visible year/week contributes once under the approved allocation rule."),
                             ("Compare matrix results and KPI cards with the same slicers.", "Identical scopes reconcile."),
                             ("Select a week that has no comparison period.", "The measure observes the approved missing-period policy.") })
                    validation.Add(new(check, expected, finding.EvidenceIds));
                Propose(target, finding, source, replacement, "Retain each visible year and week while applying the prior-year offset.");
                break;
            }
            if (target.Language == "dax" && target.Name == "Reporting Channel" && target.Content == "'Reservations'[Source Channel]" &&
                source.Content.Contains("RCI", StringComparison.OrdinalIgnoreCase) && source.Content.Contains("HOA", StringComparison.OrdinalIgnoreCase) &&
                rule is not null && request.EffectiveDate is { } effective && request.Evidence.FirstOrDefault(x =>
                    x.Kind == EvidenceKind.ReportComponent && x.Name == "Reservation Date" && x.SourceReference == target.SourceReference) is { } date)
            {
                var finding = new TechnicalFinding("ChannelMapping", "The inspected reporting column currently returns the source channel, and the model includes the approved reservation date field.",
                    FindingStatus.ConfirmedSourceObservation, [target.Id, date.Id, rule.Id], .95m);
                findings.Add(finding);
                risks.Add(new("Review downstream channel totals and how records with a missing date are grouped.", finding.EvidenceIds));
                validation.Add(new("Check RCI on the day before, on, and after the approved date.", "RCI remains unchanged before the date and reports as HOA on and after it.", finding.EvidenceIds));
                validation.Add(new("Check a record with a blank date and records from another channel.", "Both retain their original channels.", finding.EvidenceIds));
                var replacement = $"IF('Reservations'[Source Channel] = \"RCI\" && 'Reservations'[Reservation Date] >= DATE({effective.Year}, {effective.Month}, {effective.Day}), \"HOA\", 'Reservations'[Source Channel])";
                Propose(target, finding, rule, replacement, "Add the approved effective-date condition around the RCI mapping.");
                break;
            }
            var match = ScopeSum().Match(target.Content);
            var group = match.Success ? request.Evidence.FirstOrDefault(x => x.Kind == EvidenceKind.ReportComponent &&
                x.Location.Contains("/Group", StringComparison.Ordinal) && x.Name == "DepartmentGroup" &&
                Tablix(x.Location) is { } tablix && tablix == Tablix(target.Location)) : null;
            if (!match.Success || group is null || !source.Content.Contains("department", StringComparison.OrdinalIgnoreCase)) continue;
            var subtotal = new TechnicalFinding("SubtotalScope", "The subtotal expression explicitly uses the full dataset scope. The inspected Tablix defines a department group.",
                FindingStatus.SupportedStaticFinding, [target.Id, group.Id], .9m);
            findings.Add(subtotal);
            causes.Add(new(subtotal.Id, "Dataset scope may repeat the selected dataset total for each group.", [target.Id, group.Id]));
            risks.Add(new("Check surrounding totals and any consumers of this expression.", [target.Id, group.Id]));
            validation.Add(new("Select two departments with different amounts.", "Each row displays its own departmental subtotal.", [target.Id, group.Id]));
            validation.Add(new("Select one department, then verify the grand total with several departments.", "Totals reconcile to the selected rows.", [target.Id]));
            Propose(target, subtotal, source, target.Content.Replace(match.Groups["scope"].Value, group.Name, StringComparison.Ordinal),
                "Use the inspected department group as the subtotal aggregation scope.");
            break;
        }
        if (findings.Count == 0 && source is not null)
        {
            var procedure = request.Evidence.FirstOrDefault(x => x.Kind == EvidenceKind.DatabaseObject && x.Complete &&
                x.Name == "GetDepartmentTotals" && x.Content.Contains("SUM(Amount)", StringComparison.Ordinal));
            var package = request.Evidence.FirstOrDefault(x => x.Kind == EvidenceKind.DatabaseObject && x.Complete &&
                x.Language == "plsql" && x.Content.StartsWith("PACKAGE BODY REPORTING", StringComparison.Ordinal) &&
                x.Content.Contains("P_AMOUNT * 0.95", StringComparison.Ordinal));
            var specification = request.Evidence.FirstOrDefault(x => x.Kind == EvidenceKind.DatabaseObject && x.Complete &&
                x.Language == "plsql" && x.Content.StartsWith("PACKAGE REPORTING", StringComparison.Ordinal));
            if (procedure is not null && rule?.Content.Contains("SUM(Amount * 1.05)", StringComparison.Ordinal) == true)
                TechnicalChange(procedure, rule, "SUM(Amount)", "SUM(Amount * 1.05)", [procedure.Id]);
            else if (package is not null && specification is not null && rule?.Content.Contains("P_AMOUNT * 0.96", StringComparison.Ordinal) == true)
                TechnicalChange(package, rule, "P_AMOUNT * 0.95", "P_AMOUNT * 0.96", [package.Id, specification.Id]);
        }
        if (findings.Count == 0 && source is not null)
            findings.Add(new("EvidenceCoverage", "The authorized inputs were collected. Further evidence or human confirmation is needed to isolate the calculation.",
                FindingStatus.InsufficientEvidence, [source.Id], .5m));
        var summary = new ModelRecommendation(findings.Any(x => x.Status != FindingStatus.InsufficientEvidence)
            ? "The inspected definitions support a focused static finding and proposed validation."
            : "Review the collected evidence and resolve missing requirements.", findings.ToArray(), causes.ToArray(), changes.ToArray(),
            risks.ToArray(), validation.ToArray(), [], ["Verify the requirement and reproduce the behavior in an approved test environment."]);
        return Task.FromResult(new AiProviderResponse(JsonSerializer.Serialize(summary, RecommendationContract.Json), null, null));

        void Propose(AiEvidence target, TechnicalFinding finding, AiEvidence requirement, string replacement, string explanation)
        {
            if (profile.Kind == AiProviderKind.Mock && request.Stage == AiStage.Recommendation)
                changes.Add(new(target.Id, finding.Id, requirement.Id, replacement, explanation,
                    dependencies.Where(x => x.ResourceId == target.ResourceId).Select(x => x.Id).Take(12).ToArray(),
                    validation.Select(x => x.Description).ToArray(), 1));
        }

        void TechnicalChange(AiEvidence target, AiEvidence requirement, string before, string after, string[] citations)
        {
            var finding = new TechnicalFinding("ApprovedCalculation", "The captured definition uses the previous calculation. The approved requirement specifies a different calculation.",
                FindingStatus.ConfirmedSourceObservation, [.. citations, requirement.Id], .95m);
            findings.Add(finding);
            foreach (var consumer in dependencies.Where(x => x.Kind == EvidenceKind.Impact && x.ResourceId == target.ResourceId).Take(8))
                risks.Add(new($"Check whether the change alters totals for {consumer.Name}.", [target.Id, consumer.Id]));
            validation.Add(new("Compare empty results, rounding boundaries and representative values across every identified consumer.",
                "The approved calculation matches expected values and preserves input parameters, result shape, and grouping.", finding.EvidenceIds));
            Propose(target, finding, requirement, target.Content.Replace(before, after, StringComparison.Ordinal),
                "Replace the calculation named in the approved requirement.");
        }
    }

    [GeneratedRegex("""^=Sum\([^,\r\n]+,\s*"(?<scope>DepartmentSales)"\)$""", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex ScopeSum();

    private static string? Tablix(string location)
    {
        var start = location.IndexOf("/Tablix[", StringComparison.Ordinal);
        var end = start < 0 ? -1 : location.IndexOf(']', start);
        return end < 0 ? null : location[..(end + 1)];
    }
}
