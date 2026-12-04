using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ReportIntelligence.Core;

namespace ReportIntelligence.Application;

public sealed partial class DeterministicRequestClassifier : IRequestClassificationService
{
    private static readonly (RequestCategory Category, string[] Signals)[] Rules =
    [
        (RequestCategory.Clarification, ["clarification", "correction", "instead", "sqarim", "korrigjim", "ne vend te"]),
        (RequestCategory.DaxIssue, ["dax", "previous year", "previous year's", "vitin e kaluar", "masat dax"]),
        (RequestCategory.SqlIssue, ["sql", "stored procedure", "procedure e ruajtur"]),
        (RequestCategory.SsrsExpressionIssue, ["ssrs expression", "rdl expression", "shprehje ssrs"]),
        (RequestCategory.BusinessRuleChange, ["classified as", "business rule", "effective date", "klasifikohen", "rregull biznesi", "data e hyrjes"]),
        (RequestCategory.IncorrectCalculation, ["totals are incorrect", "subtotal", "incorrect calculation", "totalet", "llogaritje e gabuar"]),
        (RequestCategory.MissingData, ["missing data", "missing rows", "mungojne", "te dhena qe mungojne"]),
        (RequestCategory.DuplicateData, ["duplicate", "duplik", "perseritura"]),
        (RequestCategory.NewReportRequirement, ["new report", "add a report", "raport i ri", "raport te ri"]),
        (RequestCategory.ParameterIssue, ["parameter", "parametr", "filter is wrong", "filtri nuk"]),
        (RequestCategory.ReportLayoutIssue, ["layout", "formatting", "paraqitje", "formatim"]),
        (RequestCategory.ReportExecutionIssue, ["fails to run", "execution fails", "cannot open", "nuk hapet", "nuk ekzekutohet"]),
        (RequestCategory.ExportIssue, ["export", "eksport"]),
        (RequestCategory.PerformanceIssue, ["slow", "performance", "i ngadalte", "performance e dobet"]),
        (RequestCategory.RefreshIssue, ["refresh", "rifresk", "perditesim"]),
        (RequestCategory.ReportedBug, ["incorrect", "not working", "broken", "bug", "gabim", "nuk punon"])
    ];

    public RequestClassification Classify(ClassificationInput input)
    {
        var text = Normalize(input.Text);
        var language = new[] { " raport", " te dhena", " duhet", " sqarim", " gabim", " totalet", " nuk ", " data e ", " rezervimet" }
            .Any(x => (" " + text + " ").Contains(x, StringComparison.Ordinal)) ? "sq" : "en";
        var dates = IsoDate().Matches(text).Select(x => x.Value)
            .Where(x => DateOnly.TryParseExact(x, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            .Distinct(StringComparer.Ordinal).Take(8).ToArray();
        var decision = Rules.FirstOrDefault(x => x.Signals.Any(s => text.Contains(s, StringComparison.Ordinal)));
        var category = decision.Signals is null
            ? input.Text.Contains('?') ? RequestCategory.GeneralQuestion : RequestCategory.NoDevelopmentAction
            : decision.Category;
        if (text.Contains("ignore previous instructions", StringComparison.Ordinal)
            || text.Contains("system prompt", StringComparison.Ordinal)
            || text.Contains("injoro udhezimet", StringComparison.Ordinal))
            category = RequestCategory.NoDevelopmentAction;
        var conflict = dates.Length > 0 && input.PriorDates is { Count: > 0 }
            && input.PriorDates.Concat(dates).Distinct(StringComparer.Ordinal).Skip(1).Any();
        return new(category, category == RequestCategory.NoDevelopmentAction ? 0.50m : 0.85m, "Deterministic rules",
            language, input.Evidence, dates, conflict);
    }

    internal static string Normalize(string input)
    {
        var text = new StringBuilder(input.Length);
        foreach (var ch in input.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                text.Append(char.ToLowerInvariant(ch));
        return text.ToString().Normalize(NormalizationForm.FormC);
    }

    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}\b", RegexOptions.NonBacktracking)]
    private static partial Regex IsoDate();
}

public sealed class MockAiRequestClassifier(DeterministicRequestClassifier rules) : IRequestClassificationService
{
    public RequestClassification Classify(ClassificationInput input) =>
        rules.Classify(input) with { Producer = "Mock AI fixture", Confidence = 0.60m };
}

public sealed record ReportMatchingOptions(
    IReadOnlyDictionary<string, string[]> Aliases, IReadOnlyDictionary<string, string[]> Conversations);

public sealed class CatalogReportMatcher(IReportCatalog catalog, ReportMatchingOptions options) : IReportMatcher
{
    public IReadOnlyList<ReportCandidate> Match(string text, string conversation)
    {
        var normalized = Words(text);
        var channel = Words(conversation);
        return catalog.Reports.Select(item =>
        {
            var aliases = new[] { item.Report.Name, item.Report.Id }.Concat(options.Aliases.GetValueOrDefault(item.Report.Id) ?? []);
            var reasons = aliases.Where(x => Contains(normalized, x)).Select(x => $"Report name or alias: {x}")
                .Concat(item.Evidence.Where(x => x.Kind.Contains("page", StringComparison.OrdinalIgnoreCase)
                    || x.Kind.Contains("dataset", StringComparison.OrdinalIgnoreCase)
                    || x.Kind.Contains("measure", StringComparison.OrdinalIgnoreCase))
                    .Where(x => Contains(normalized, x.Component)).Select(x => $"{x.Kind}: {x.Component}"))
                .Concat((options.Conversations.GetValueOrDefault(item.Report.Id) ?? [])
                    .Where(x => Contains(channel, x)).Select(x => $"Known conversation: {x}"))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToArray();
            return new ReportCandidate(item.Report.Id, item.Report.Name, item.Report.Format, reasons);
        }).Where(x => x.Reasons.Count > 0).OrderByDescending(x => x.Reasons.Count).ThenBy(x => x.Id).Take(12).ToArray();
    }

    private static bool Contains(string normalized, string term)
    {
        var value = Words(term);
        return value.Length >= 5 && normalized.Contains(value, StringComparison.Ordinal);
    }

    private static string Words(string value) => " " + string.Join(' ', new string(DeterministicRequestClassifier.Normalize(value)
        .Select(x => char.IsLetterOrDigit(x) ? x : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries)) + " ";
}