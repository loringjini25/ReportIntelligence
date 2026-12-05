using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AnalysisServices.Tabular;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.PowerBI;

public sealed class PowerBiPbipProvider : IReportingProvider
{
    public string Name => nameof(PowerBiPbipProvider);
    public bool Accepts(ReportFormat format) => format == ReportFormat.PBIP;
    public IReadOnlyList<ProviderCapability> Capabilities { get; } = ProviderCapabilities.Static(
        InspectionOperation.Discovery, InspectionOperation.Metadata, InspectionOperation.Definition,
        InspectionOperation.SemanticModel, InspectionOperation.Visuals, InspectionOperation.StaticValidation,
        InspectionOperation.Dependencies, InspectionOperation.VersionComparison);

    public async Task<InspectionResult> InspectAsync(ReportInput input, CancellationToken token)
    {
        var b = new InspectionBuilder(Name, Capabilities);
        var definitionAvailable = false;
        using var project = input.Json(input.Entry);
        var version = Text(project.RootElement, "version");
        if (version != "1.0")
        {
            b.Limitations.Add($"Unsupported PBIP project version: {version}. No components are assumed absent.");
            return b.Build(version, false);
        }
        foreach (var artifact in project.RootElement.GetProperty("artifacts").EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (!artifact.TryGetProperty("report", out var report)) continue;
            var folder = input.Reference(input.Entry, report.GetProperty("path").GetString()!);
            var pbir = input.Resolve(input.Relative(Path.Combine(folder, "definition.pbir")));
            if (!File.Exists(pbir)) { b.Limitations.Add("Report definition.pbir is unavailable."); continue; }
            using var definition = input.Json(pbir);
            var dv = Text(definition.RootElement, "version");
            if (dv is not ("1.0" or "4.0")) { b.Limitations.Add($"Unsupported definition.pbir version: {dv}."); continue; }
            if (definition.RootElement.TryGetProperty("datasetReference", out var dataset))
            {
                if (dataset.TryGetProperty("byPath", out var byPath))
                {
                    var model = input.Reference(pbir, byPath.GetProperty("path").GetString()!);
                    await ReadModel(input, model, b, token);
                }
                else
                {
                    b.Add("ExternalModel", "Shared semantic model", dataset.GetRawText(), "json", input.Relative(pbir), "/datasetReference", ownership: "Remote model reference");
                    b.Limitations.Add("Thin report: shared model metadata is inaccessible; report-level measures are inspected independently. Local composite extensions may coexist with remote tables.");
                }
            }
            foreach (var file in input.Files(folder).Where(x => x.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
            {
                token.ThrowIfCancellationRequested();
                using var doc = input.Json(file);
                if (!SupportedSchema(doc.RootElement, b, input.Relative(file))) continue;
                var name = Path.GetFileName(file);
                var kind = name switch
                {
                    "page.json" => "Page", "visual.json" => "Visual", "reportExtensions.json" => "ReportExtensions",
                    "report.json" => "Report", "bookmark.json" => "Bookmark", _ => "Definition"
                };
                var component = b.Add(kind, Text(doc.RootElement, "displayName", Text(doc.RootElement, "name", name)),
                    doc.RootElement.GetRawText(), "json", input.Relative(file), "/");
                if (kind is "Page" or "Visual" or "Report" or "ReportExtensions") definitionAvailable = true;
                Walk(doc.RootElement, "/", component, input.Relative(file), b);
                if (kind == "ReportExtensions") Extensions(doc.RootElement, component, input.Relative(file), b);
            }
        }
        b.Limitations.Add("PBIR recognized schema families are parsed structurally; semantic DAX validation and runtime visual rendering are unavailable. Unknown schemas remain incomplete.");
        if (!b.Limitations.Any(x => x.StartsWith("Unsupported", StringComparison.Ordinal) || x.StartsWith("Missing JSON", StringComparison.Ordinal)))
            b.CompleteKinds.UnionWith(new[] { "Page", "Visual", "Filter", "ReportMeasure", "Bookmark" });
        AddReferences(b);
        return b.Build("PBIP " + version + "; recognized PBIR schemas; TOM 19.120.1", definitionAvailable);
    }

    private static bool SupportedSchema(JsonElement root, InspectionBuilder b, string source)
    {
        if (!root.TryGetProperty("$schema", out var schema)) { b.Limitations.Add($"Missing JSON schema: {source}; completeness is unknown."); return true; }
        var value = schema.GetString() ?? "";
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Host != "developer.microsoft.com"
            || !Regex.IsMatch(uri.AbsolutePath, @"^/json-schemas/fabric/item/report/definition/(?:page/(?:1\.0\.0|2\.0\.0)|visualContainer/(?:1\.0\.0|2\.0\.0|2\.1\.0)|report/(?:1\.0\.0|2\.0\.0|3\.0\.0|3\.1\.0)|reportExtension/1\.0\.0|pagesMetadata/1\.0\.0|bookmark/1\.0\.0|bookmarksMetadata/1\.0\.0)/schema\.json$", RegexOptions.CultureInvariant))
        { b.Limitations.Add($"Unsupported JSON schema in {source}: {value}"); return false; }
        return true;
    }

    private static void Walk(JsonElement value, string location, ReportComponent parent, string source, InspectionBuilder b)
    {
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var p in value.EnumerateObject())
            {
                var kind = p.Name switch
                {
                    "filterConfig" or "filters" => "Filter", "visualInteractions" => "Interaction", "drillThrough" => "DrillThrough",
                    "query" => "VisualQuery", "Measure" or "Column" => "FieldReference", _ => null
                };
                if (kind is not null) b.Add(kind, parent.Name + ": " + p.Name, p.Value.GetRawText(), "json", source, location + p.Name, parent.Id);
                Walk(p.Value, location + p.Name + "/", parent, source, b);
            }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            var i = 0; foreach (var item in value.EnumerateArray()) Walk(item, location + i++ + "/", parent, source, b);
        }
    }

    private static void Extensions(JsonElement root, ReportComponent parent, string source, InspectionBuilder b)
    {
        if (!root.TryGetProperty("entities", out var entities)) return;
        foreach (var entity in entities.EnumerateArray())
            if (entity.TryGetProperty("measures", out var measures))
                foreach (var m in measures.EnumerateArray())
                    b.Add("ReportMeasure", Text(m, "name"), Text(m, "expression"), "dax", source,
                        "/entities/" + Text(entity, "name") + "/measures/" + Text(m, "name"), parent.Id, "Report-level");
    }

    private static async Task ReadModel(ReportInput input, string folder, InspectionBuilder b, CancellationToken token)
    {
        if (!Directory.Exists(folder)) { b.Limitations.Add("Referenced local semantic model is unavailable."); return; }
        var files = input.Files(folder);
        var pbism = files.FirstOrDefault(x => x.EndsWith("definition.pbism", StringComparison.OrdinalIgnoreCase));
        if (pbism is not null)
        {
            using var properties = input.Json(pbism);
            var pv = Text(properties.RootElement, "version");
            if (pv is not ("1.0" or "4.0" or "4.2")) { b.Limitations.Add("Unsupported semantic model project version: " + pv); return; }
        }
        var bim = files.FirstOrDefault(x => Path.GetFileName(x).Equals("model.bim", StringComparison.OrdinalIgnoreCase));
        if (bim is not null)
        {
            using var doc = input.Json(bim); ReadModelJson(doc.RootElement, input.Relative(bim), b); return;
        }
        var tmdl = files.Where(x => x.EndsWith(".tmdl", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (tmdl.Length == 0) { b.Limitations.Add("Semantic model definition unavailable."); return; }
        var definition = Path.Combine(folder, "definition");
        // TOM reads only buffered, validated copies. It never gets the original filesystem tree.
        var temp = Path.Combine(Path.GetTempPath(), "ReportIntelligence-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            foreach (var file in tmdl)
            {
                var relative = Path.GetRelativePath(definition, file);
                if (relative.StartsWith("..", StringComparison.Ordinal)) throw new InvalidDataException("TMDL is outside the definition directory.");
                var target = Path.Combine(temp, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await File.WriteAllBytesAsync(target, input.Read(file), token);
                b.Add("Tmdl", Path.GetFileName(file), input.Text(file), "tmdl", input.Relative(file), "/");
            }
            var model = TmdlSerializer.DeserializeModelFromFolder(temp);
            using var json = JsonDocument.Parse(Microsoft.AnalysisServices.Tabular.JsonSerializer.SerializeObject(model));
            ReadModelJson(json.RootElement, input.Relative(Path.Combine(definition, "model.tmdl")), b);
        }
        catch (Exception e) when (e is not (OperationCanceledException or UnauthorizedAccessException or IOException))
        {
            b.Limitations.Add("TMDL could not be deserialized by Microsoft TOM. Raw bounded TMDL evidence is retained; model completeness is unknown.");
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    internal static void ReadModelJson(JsonElement root, string source, InspectionBuilder b)
    {
        var model = root.TryGetProperty("model", out var nested) ? nested : root;
        var top = b.Add("SemanticModel", Text(model, "name", "Model"), "Tabular metadata", "json", source, "/model", ownership: "Local model");
        if (model.TryGetProperty("tables", out var tables))
            foreach (var table in tables.EnumerateArray())
            {
                var tableName = Text(table, "name");
                var tableSource = b.Components.FirstOrDefault(c => c.Kind == "Tmdl" && Regex.IsMatch(c.Definition,
                    "(?m)^table (?:'" + Regex.Escape(tableName.Replace("'", "''")) + "'|" + Regex.Escape(tableName) + ")\\s*$", RegexOptions.CultureInvariant))?.Source ?? source;
                var t = b.Add("Table", tableName, "Table metadata", "json", tableSource, "/tables/" + tableName, top.Id, "Local model");
                foreach (var (property, kind, language) in new[] { ("columns", "Column", "dax"), ("measures", "Measure", "dax"), ("partitions", "Partition", "m"), ("calculationGroup", "CalculationGroup", "json") })
                {
                    if (!table.TryGetProperty(property, out var values)) continue;
                    if (values.ValueKind != JsonValueKind.Array) { b.Add(kind, t.Name, values.GetRawText(), language, source, t.Location + "/" + property, t.Id, "Local model"); continue; }
                    foreach (var value in values.EnumerateArray())
                    {
                        b.Add(kind, Text(value, "name"), value.TryGetProperty("expression", out var expression) ? Expression(expression) : value.GetRawText(),
                            language, tableSource, t.Location + "/" + property + "/" + Text(value, "name"), t.Id, "Local model");
                        if (kind == "Partition" && value.TryGetProperty("source", out var partitionSource) && partitionSource.TryGetProperty("expression", out var m))
                            b.Add("PowerQuery", t.Name + ": " + Text(value, "name"), Expression(m), "m", tableSource, t.Location + "/partitions/" + Text(value, "name") + "/source", t.Id, "Local model");
                    }
                }
            }
        foreach (var (property, kind) in new[] { ("relationships", "Relationship"), ("expressions", "PowerQuery"), ("dataSources", "DataSource"), ("roles", "Role") })
            if (model.TryGetProperty(property, out var array)) foreach (var value in array.EnumerateArray())
                b.Add(kind, Text(value, "name"), value.GetRawText(), kind == "PowerQuery" ? "m" : "json", source, "/" + property + "/" + Text(value, "name"), top.Id, "Local model");
        b.CompleteKinds.UnionWith(new[] { "Table", "Column", "Measure", "Partition", "Relationship", "PowerQuery", "DataSource", "Role" });
    }

    private static string Expression(JsonElement e) => e.ValueKind == JsonValueKind.Array ? string.Join('\n', e.EnumerateArray().Select(x => x.GetString())) : e.GetString() ?? "";
    internal static string Text(JsonElement root, string name, string fallback = "") => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback : fallback;

    private static void AddReferences(InspectionBuilder b)
    {
        for (var index = 0; index < b.Components.Count; index++)
        {
            var item = b.Components[index];
            if (item.Kind == "Visual")
            {
                var page = b.Components.FirstOrDefault(x => x.Kind == "Page" && item.Source.StartsWith(x.Source[..x.Source.LastIndexOf('/')]+"/visuals/", StringComparison.Ordinal));
                if (page is not null) b.Components[index] = item with { ParentId = page.Id };
            }
        }
        foreach (var item in b.Components.ToArray())
        {
            if (item.ParentId is { } parent) b.Dependencies.Add(new(parent, item.Id, item.Name, "Contains", item.Source + "#" + item.Location, true));
            if (item.Kind == "FieldReference")
            {
                using var field = JsonDocument.Parse(item.Definition);
                var property = Text(field.RootElement, "Property");
                var entity = field.RootElement.TryGetProperty("Expression", out var exp) && exp.TryGetProperty("SourceRef", out var sr) ? Text(sr, "Entity") : "";
                var tables = b.Components.Where(x => x.Kind == "Table" && x.Name == entity).Select(x => x.Id).ToHashSet();
                var targets = b.Components.Where(x => x.Name == property && (x.Kind == "ReportMeasure" || x.Kind is "Measure" or "Column" && x.ParentId is { } p && tables.Contains(p))).ToArray();
                b.Dependencies.Add(new(item.Id, targets.Length == 1 ? targets[0].Id : null, entity + "." + property, "Visual field reference", item.Source + "#" + item.Location, targets.Length == 1));
                if (targets.Length != 1) b.Finding(item.Id, item.Definition, "Visual field reference is unresolved or ambiguous; shared model evidence may be required.", .8m);
            }
            if (item.Kind == "Relationship")
            {
                using var relationship = JsonDocument.Parse(item.Definition);
                foreach (var side in new[] { "from", "to" })
                {
                    var table = Text(relationship.RootElement, side + "Table"); var column = Text(relationship.RootElement, side + "Column");
                    var tableIds = b.Components.Where(x => x.Kind == "Table" && x.Name == table).Select(x => x.Id).ToHashSet();
                    var targets = b.Components.Where(x => x.Kind == "Column" && x.Name == column && x.ParentId is { } p && tableIds.Contains(p)).ToArray();
                    b.Dependencies.Add(new(item.Id, targets.Length == 1 ? targets[0].Id : null, table + "." + column, "Relationship endpoint", item.Source + "#" + item.Location, targets.Length == 1));
                    if (targets.Length != 1) b.Finding(item.Id, item.Definition, "Relationship endpoint metadata is missing or inconsistent.");
                }
            }
            if (item.Kind is not ("Measure" or "ReportMeasure" or "Column")) continue;
            foreach (Match m in Regex.Matches(item.Definition, @"\[([^\]]+)\]", RegexOptions.CultureInvariant))
            {
                var targets = b.Components.Where(x => x.Name == m.Groups[1].Value && x.Kind is "Measure" or "ReportMeasure" or "Column").ToArray();
                b.Dependencies.Add(new(item.Id, targets.Length == 1 ? targets[0].Id : null, m.Value, "DAX reference", item.Source + "#" + item.Location, false));
                if (targets.Length == 0) b.Finding(item.Id, m.Value, "Unresolved DAX reference; lexical analysis cannot resolve external models or all DAX scopes.", .65m);
            }
        }
    }
}
