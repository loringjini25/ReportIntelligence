using System.Xml;
using System.Xml.Linq;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.SSRS;

public sealed class RdlInspector
{
    public ReportInspection Inspect(ReportSummary report, string path)
    {
        using var input = new MemoryStream(ReportFiles.ReadDefinition(path));
        using var reader = XmlReader.Create(input, new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = ReportFiles.MaximumDefinitionBytes
        });
        var root = XDocument.Load(reader).Root;
        if (root is null || root.Name.LocalName != "Report"
            || !root.Name.NamespaceName.StartsWith("http://schemas.microsoft.com/sqlserver/reporting/", StringComparison.Ordinal))
        {
            throw new InvalidDataException("An SSRS report definition is required.");
        }

        var ns = root.Name.Namespace;
        var datasets = root.Descendants(ns + "DataSet").Select(x =>
            Item("Dataset", x, x.Element(ns + "SharedDataSet")?.Element(ns + "SharedDataSetReference")?.Value
                ?? x.Element(ns + "Query")?.Element(ns + "CommandText")?.Value ?? "Query unavailable"));
        var parameters = root.Descendants(ns + "ReportParameter").Select(x =>
            Item("Parameter", x, x.Element(ns + "DataType")?.Value ?? "Type unavailable"));
        var groups = root.Descendants(ns + "Group").Select(x =>
            Item("Group", x, string.Join(", ", x.Descendants(ns + "GroupExpression").Select(y => y.Value))));
        var expressions = root.Descendants(ns + "TextRun")
            .Select(x => (TextBox: x.Ancestors(ns + "Textbox").FirstOrDefault(), Value: x.Element(ns + "Value")?.Value))
            .Where(x => x.TextBox is not null && x.Value?.StartsWith('=') == true)
            .Select(x => Item("Expression", x.TextBox!, x.Value!));
        var subreports = root.Descendants(ns + "Subreport").Select(x =>
            Item("Subreport", x, x.Element(ns + "ReportName")?.Value ?? "Target unavailable"));
        var sources = root.Descendants(ns + "DataSource").Select(x =>
            Item("Data source", x, x.Element(ns + "DataSourceReference")?.Value ?? "Embedded source"));
        var items = parameters.Concat(datasets).Concat(groups).Concat(expressions).Concat(subreports).Concat(sources)
            .Take(ReportFiles.MaximumEvidence + 1).ToArray();
        var limits = new List<string> { "Static definition only. Runtime rendering and execution logs were not inspected." };
        if (items.Length > ReportFiles.MaximumEvidence)
        {
            limits.Add("Additional evidence was omitted from the bounded response.");
        }

        return new(report, items.Take(ReportFiles.MaximumEvidence).ToArray(), limits);
    }

    private static Evidence Item(string kind, XElement x, string detail) =>
        ReportFiles.Item(kind, x.Attribute("Name")?.Value ?? "Unnamed", detail);
}