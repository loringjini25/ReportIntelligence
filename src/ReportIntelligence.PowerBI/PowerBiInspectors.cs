using System.Text.Json;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.PowerBI;

public sealed class PbixExportInspector
{
    public ReportInspection Inspect(ReportSummary report, string approvedExport)
    {
        using var snapshot = ReportFiles.ReadJson(approvedExport);
        var root = snapshot.RootElement;
        var evidence = root.GetProperty("evidence").EnumerateArray().Take(ReportFiles.MaximumEvidence)
            .Select(x => ReportFiles.Item(RequiredText(x, "kind"), RequiredText(x, "component"), RequiredText(x, "detail")))
            .ToArray();
        return new(report, evidence,
            ["Inspection covers the bundled, normalized export evidence. The PBIX binary and live semantic model were unavailable.",
             "Missing report components require an authorized export or a supported semantic model connection."]);
    }

    private static string RequiredText(JsonElement root, string property) =>
        root.GetProperty(property).GetString() ?? throw new InvalidDataException($"Missing {property}.");
}

public sealed class PbipInspector
{
    public ReportInspection Inspect(ReportSummary report, string projectFile, string reportEvidenceFile, string modelEvidenceFile)
    {
        using var project = ReportFiles.ReadJson(projectFile);
        using var page = ReportFiles.ReadJson(reportEvidenceFile);
        var reportPath = project.RootElement.GetProperty("artifacts")[0].GetProperty("report").GetProperty("path").GetString()
            ?? throw new InvalidDataException("The project does not identify a report.");
        var pageName = page.RootElement.GetProperty("displayName").GetString()
            ?? throw new InvalidDataException("The page has no display name.");
        var items = new List<Evidence>
        {
            ReportFiles.Item("Project reference", "Report artifact", reportPath),
            ReportFiles.Item("PBIR page", pageName, "Page definition")
        };
        var declarations = ReportFiles.ReadText(modelEvidenceFile).Split('\n').Select(x => x.Trim())
            .Where(x => x.StartsWith("measure ", StringComparison.Ordinal)
                || x.StartsWith("table ", StringComparison.Ordinal)
                || x.StartsWith("column ", StringComparison.Ordinal)
                || x.StartsWith("relationship ", StringComparison.Ordinal))
            .Take(ReportFiles.MaximumEvidence - items.Count)
            .Select(x => ReportFiles.Item("TMDL declaration", Path.GetFileName(modelEvidenceFile), x));
        items.AddRange(declarations);
        return new(report, items,
            ["Inspection covers the configured PBIR page and TMDL declaration file. Multiline expressions, model validation, and runtime behavior require deeper inspection."]);
    }
}