using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.SSRS;

public class SsrsRdlProvider : IReportingProvider
{
    public virtual string Name => nameof(SsrsRdlProvider);
    public bool Accepts(ReportFormat format) => format == ReportFormat.RDL;
    public IReadOnlyList<ProviderCapability> Capabilities { get; } = ProviderCapabilities.Static(
        InspectionOperation.Discovery, InspectionOperation.Metadata, InspectionOperation.Definition,
        InspectionOperation.StaticValidation, InspectionOperation.Dependencies, InspectionOperation.VersionComparison);
    private static readonly HashSet<string> Namespaces = new(new[] { "2003/10", "2005/01", "2008/01", "2010/01", "2016/01" }
        .Select(x => "http://schemas.microsoft.com/sqlserver/reporting/" + x + "/reportdefinition"), StringComparer.Ordinal);

    public Task<InspectionResult> InspectAsync(ReportInput input, CancellationToken token)
    {
        var b = new InspectionBuilder(Name, Capabilities);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var schema = Read(input.Entry, 0);
        b.Limitations.Add("SQL object references are lexical evidence only; full database dependencies belong to Phase 5. No dataset, stored procedure, custom code or report execution occurred.");
        return Task.FromResult(b.Build(schema));

        string Read(string file, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 12 || visited.Count >= 128) throw new InvalidDataException("Dependency traversal budget exceeded.");
            if (!visited.Add(file)) { b.Limitations.Add("Circular or repeated dependency was not traversed again."); return "dependency"; }
            var doc = EvidenceSafety.Xml(input.Read(file));
            var root = doc.Root ?? throw new InvalidDataException("Empty XML definition.");
            var ns = root.Name.Namespace;
            var source = input.Relative(file);
            var shared = Path.GetExtension(file).Equals(".rsd", StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(file).Equals(".rds", StringComparison.OrdinalIgnoreCase);
            if (!shared && (root.Name.LocalName != "Report" || !Namespaces.Contains(ns.NamespaceName)))
            {
                b.Limitations.Add("Unsupported RDL namespace: " + ns.NamespaceName);
                return ns.NamespaceName;
            }
            if (shared && !(ns.NamespaceName == "http://schemas.microsoft.com/sqlserver/reporting/2010/01/shareddatasetdefinition"
                || ns.NamespaceName == "" && root.Name.LocalName == "RptDataSource" || Namespaces.Contains(ns.NamespaceName)))
                throw new InvalidDataException("Unsupported shared definition namespace.");
            var elements = root.DescendantsAndSelf().Where(x => x.Name.Namespace == ns).ToArray();
            var mapped = new Dictionary<XElement, ReportComponent>();
            foreach (var element in elements)
            {
                var kind = element.Name.LocalName switch
                {
                    "DataSource" or "RptDataSource" => "DataSource", "DataSet" => "Dataset", "Field" => "Field",
                    "ReportParameter" => "Parameter", "QueryParameter" => "QueryParameter", "Query" => "Query",
                    "Group" => "TablixGroup", "Subreport" => "Subreport", "CodeModule" => "Assembly",
                    "Tablix" or "Table" or "Matrix" or "Textbox" or "Rectangle" or "Chart" or "Image" or "Page" or "PageHeader" or "PageFooter" or "Visibility" or "PageBreak" => "Layout",
                    "Filter" => "Filter", "SortExpression" => "Sort", _ => null
                };
                if (kind is null) continue;
                var parent = element.Ancestors().FirstOrDefault(mapped.ContainsKey);
                var location = Location(element);
                var clone = new XElement(element);
                foreach (var secret in clone.DescendantsAndSelf().Where(x => x.Name.LocalName is "ConnectString" or "ConnectionString" or "Password" or "UserName" or "UserID").ToArray()) secret.Value = "[REDACTED]";
                var name = element.Attribute("Name")?.Value ?? element.Name.LocalName + "@" + ((IXmlLineInfo)element).LineNumber;
                var item = b.Add(kind, name, kind == "Query" ? element.Element(ns + "CommandText")?.Value ?? clone.ToString() : clone.ToString(),
                    kind == "Query" ? QueryLanguage(element) : "xml", source, location, parent is null ? null : mapped[parent].Id);
                mapped[element] = item;
                if (item.ParentId is { } parentId) b.Dependencies.Add(new(parentId, item.Id, item.Name, "Contains", source + "#" + location, true));
                if (kind == "Query")
                {
                    var command = element.Element(ns + "CommandType")?.Value;
                    if (command == "StoredProcedure") b.Dependencies.Add(new(item.Id, null, item.Definition, "Stored procedure", source + "#" + location, false));
                    foreach (Match match in Regex.Matches(item.Definition, @"(?i)\b(?:FROM|JOIN|EXEC(?:UTE)?)\s+([\w.\[\]\""$#]+)", RegexOptions.CultureInvariant))
                        b.Dependencies.Add(new(item.Id, null, match.Groups[1].Value, "Database object (unresolved)", source + "#" + location, false));
                }
            }
            var parameters = elements.Where(x => x.Name.LocalName == "ReportParameter").Select(x => x.Attribute("Name")?.Value).ToHashSet(StringComparer.Ordinal);
            var datasets = elements.Where(x => x.Name.LocalName == "DataSet").Select(x => x.Attribute("Name")?.Value).ToHashSet(StringComparer.Ordinal);
            var groups = elements.Where(x => x.Name.LocalName == "Group").Select(x => x.Attribute("Name")?.Value).ToHashSet(StringComparer.Ordinal);
            foreach (var element in elements.Where(x => !x.HasElements && x.Value.TrimStart().StartsWith('=')))
            {
                var parent = element.Ancestors().FirstOrDefault(mapped.ContainsKey);
                var item = b.Add("Expression", parent is null ? element.Name.LocalName : mapped[parent].Name + ": " + element.Name.LocalName,
                    element.Value, "vb", source, Location(element), parent is null ? null : mapped[parent].Id);
                foreach (Match match in Regex.Matches(item.Definition, @"\b(Fields|Parameters|ReportItems|Globals|Variables)!(?:([A-Za-z_][\w]*)|\[([^\]]+)\])", RegexOptions.CultureInvariant))
                {
                    var targetName = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;
                    var targetKind = match.Groups[1].Value switch { "Fields" => "Field", "Parameters" => "Parameter", "ReportItems" => "Layout", _ => "Unknown" };
                    var targets = mapped.Values.Where(x => x.Kind == targetKind && x.Name == targetName).ToArray();
                    var datasetName = element.Ancestors().Select(x => x.Element(ns + "DataSetName")?.Value).FirstOrDefault(x => x is not null);
                    if (targetKind == "Field" && datasetName is not null)
                    {
                        var ds = mapped.Values.FirstOrDefault(x => x.Kind == "Dataset" && x.Name == datasetName);
                        targets = targets.Where(x => x.ParentId == ds?.Id).ToArray();
                    }
                    b.Dependencies.Add(new(item.Id, targets.Length == 1 ? targets[0].Id : null, match.Value, "Expression reference", source + "#" + item.Location, targets.Length == 1));
                    if (targetKind == "Parameter" && !parameters.Contains(targetName) || targetKind == "Field" && targets.Length == 0)
                        b.Finding(item.Id, match.Value, "Missing or inaccessible " + targetKind.ToLowerInvariant() + " reference.");
                }
                foreach (Match scope in Regex.Matches(item.Definition, @"(?i)\b(?:Sum|Count|CountDistinct|First|Last|RunningValue)\([^\r\n]*?,\s*""([^""]+)""\s*\)", RegexOptions.CultureInvariant))
                    if (!datasets.Contains(scope.Groups[1].Value) && !groups.Contains(scope.Groups[1].Value))
                        b.Finding(item.Id, scope.Value, "Unresolved aggregate scope (lexical check).", .8m);
            }
            foreach (var element in elements.Where(x => x.Name.LocalName is "DataSetName" or "DataSourceName"))
            {
                var names = element.Name.LocalName == "DataSetName" ? datasets : mapped.Values.Where(x => x.Kind == "DataSource").Select(x => (string?)x.Name).ToHashSet();
                if (!names.Contains(element.Value)) b.Finding(source, Location(element), "Unresolved " + element.Name.LocalName + ": " + element.Value);
            }
            foreach (var reference in elements.Where(x => x.Name.LocalName is "SharedDataSetReference" or "DataSourceReference" or "ReportName"))
            {
                var parent = reference.Ancestors().FirstOrDefault(mapped.ContainsKey);
                var extension = reference.Name.LocalName switch { "SharedDataSetReference" => ".rsd", "DataSourceReference" => ".rds", _ => ".rdl" };
                var target = reference.Value;
                string? resolved = null;
                if (!target.StartsWith('/') && !Path.IsPathRooted(target) && !target.Contains(':'))
                {
                    var candidate = input.Reference(file, Path.HasExtension(target) ? target : target + extension);
                    if (File.Exists(candidate)) { resolved = input.Relative(candidate); Read(candidate, depth + 1); }
                }
                b.Dependencies.Add(new(parent is null ? source : mapped[parent].Id, null, target,
                    resolved is null ? "Unresolved shared dependency" : "Inspected local dependency", source + "#" + Location(reference), resolved is not null));
                if (resolved is null) b.Finding(parent is null ? source : mapped[parent].Id, Location(reference), "Shared dependency was not inspected: " + target);
            }
            var page = elements.FirstOrDefault(x => x.Name.LocalName == "Page");
            var bodyWidth = elements.Where(x => x.Name.LocalName == "Body").Select(x => x.Element(ns + "Width")?.Value).FirstOrDefault(x => x is not null)
                ?? root.Element(ns + "Width")?.Value;
            if (page is not null && Inches(bodyWidth) + Inches(page.Element(ns + "LeftMargin")?.Value) + Inches(page.Element(ns + "RightMargin")?.Value) > Inches(page.Element(ns + "PageWidth")?.Value)
                && Inches(page.Element(ns + "PageWidth")?.Value) > 0)
                b.Finding(source, Location(page), "Body width plus margins may exceed page width; PDF pagination requires rendering verification.", .85m);
            if (!shared) b.CompleteKinds.UnionWith(new[] { "Dataset", "Parameter", "Expression", "Query", "QueryParameter", "Field", "Layout", "TablixGroup", "Subreport", "DataSource", "Filter", "Sort" });
            return ns.NamespaceName;
        }
    }
    private static string Location(XElement element) => string.Join('/', element.AncestorsAndSelf().Reverse()
        .Select(x => x.Name.LocalName + (x.Attribute("Name") is { } n ? "[@Name='" + n.Value + "']" : "[" + (x.ElementsBeforeSelf(x.Name).Count() + 1) + "]")));
    private static string QueryLanguage(XElement query)
    {
        var value = query.Element(query.Name.Namespace + "CommandText")?.Value.TrimStart() ?? "";
        return value.StartsWith("EVALUATE", StringComparison.OrdinalIgnoreCase) ? "dax" : value.Contains(" ON COLUMNS", StringComparison.OrdinalIgnoreCase) ? "mdx" : "sql";
    }
    private static double Inches(string? value)
    {
        if (value is null) return 0;
        var match = Regex.Match(value, @"^([\d.]+)(in|cm|mm|pt)$", RegexOptions.CultureInvariant);
        if (!double.TryParse(match.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)) return 0;
        return match.Groups[2].Value switch { "cm" => number / 2.54, "mm" => number / 25.4, "pt" => number / 72, _ => number };
    }
}

public sealed class PowerBiPaginatedReportProvider : SsrsRdlProvider
{
    public override string Name => nameof(PowerBiPaginatedReportProvider);
}
