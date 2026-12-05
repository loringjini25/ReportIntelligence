using System.Text.Json;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.SSRS;

public class SsrsReportServerProvider(ReportingEnvironment environment, ReportingHttp http) : IRemoteReportingProvider
{
    public string EnvironmentId => environment.Id;
    public virtual SourceKind Kind => SourceKind.SsrsServer;
    public virtual string Name => nameof(SsrsReportServerProvider);
    public IReadOnlyList<ProviderCapability> Capabilities { get; } = ProviderCapabilities.Static(
        InspectionOperation.Discovery, InspectionOperation.Metadata, InspectionOperation.Definition,
        InspectionOperation.StaticValidation, InspectionOperation.Dependencies, InspectionOperation.VersionComparison);
    private void Container(string container)
    {
        if (!environment.ApprovedContainers.Contains(container, StringComparer.Ordinal) || !container.StartsWith('/') || container.Contains("..", StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Server folder is not approved.");
    }
    public async Task<IReadOnlyList<RemoteReport>> DiscoverAsync(string container, CancellationToken token)
    {
        Container(container);
        using var doc = await http.JsonAsync("CatalogItems", token);
        return doc.RootElement.GetProperty("value").EnumerateArray().Where(x => InFolder(x, container))
            .Where(x => Text(x, "Type") is "Report" or "PowerBIReport").Take(1000)
            .Select(x => new RemoteReport(Text(x, "Id"), Text(x, "Name"), Text(x, "Type") == "PowerBIReport" ? ReportFormat.PBIX : ReportFormat.RDL, null, Text(x, "ModifiedDate"))).ToArray();
    }
    public async Task<InspectionResult> InspectAsync(string container, string reportId, ReportFormat format, CancellationToken token)
    {
        Container(container);
        if (!Guid.TryParse(reportId, out var id)) throw new InvalidDataException("Invalid server report identifier.");
        var entity = format == ReportFormat.PBIX ? "PowerBIReports" : "Reports";
        using var metadata = await http.JsonAsync(entity + "(" + id + ")", token);
        if (!InFolder(metadata.RootElement, container)) throw new UnauthorizedAccessException("Report leaves the approved folder.");
        if (format == ReportFormat.PBIX)
        {
            var b = new InspectionBuilder(Name, Capabilities.Select(x => x.Operation is InspectionOperation.Definition or InspectionOperation.StaticValidation ? x with { Supported = false, Detail = "PBIX binary download is not semantic or visual inspection; use Desktop or authorized PBIP import." } : x).ToArray());
            b.Add("ReportMetadata", Text(metadata.RootElement, "Name"), metadata.RootElement.GetRawText(), "json", "report-server", "/" + id);
            b.Limitations.Add("Report Server PBIX metadata only. Binary downloading, runtime execution and rendering are disabled.");
            return b.Build("Report Server REST v2.0", false);
        }
        var definition = await http.GetAsync(entity + "(" + id + ")/Content/$value", token);
        var temp = Path.Combine(Path.GetTempPath(), "ReportIntelligence-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var file = Path.Combine(temp, "report.rdl"); await File.WriteAllBytesAsync(file, definition, token);
            var result = await new SsrsRdlProvider().InspectAsync(new(new("server-import", temp), "report.rdl", ReportFormat.RDL), token);
            return result with { Provider = Name, Limitations = result.Limitations.Concat(new[] { "Server REST v2.0 definition retrieved using GET. Shared server dependencies are unresolved unless separately imported. SOAP-only servers require an explicit definition import; SOAP is unsupported in this release." }).ToArray() };
        }
        finally { Directory.Delete(temp, true); }
    }
    private static string Text(JsonElement x, string name) => x.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private static bool InFolder(JsonElement item, string container)
    {
        var path = Text(item, "Path"); return container == "/" ? path.StartsWith('/') : path.StartsWith(container.TrimEnd('/') + "/", StringComparison.Ordinal);
    }
}
public sealed class PowerBiReportServerProvider(ReportingEnvironment environment, ReportingHttp http) : SsrsReportServerProvider(environment, http)
{
    public override SourceKind Kind => SourceKind.PowerBiReportServer;
    public override string Name => nameof(PowerBiReportServerProvider);
}
