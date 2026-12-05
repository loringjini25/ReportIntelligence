using System.Text.Json;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.PowerBI;

public sealed class PowerBiServiceProvider(ReportingEnvironment environment, ReportingHttp http) : IRemoteReportingProvider
{
    public string EnvironmentId => environment.Id;
    public SourceKind Kind => SourceKind.PowerBiWorkspace;
    public IReadOnlyList<ProviderCapability> Capabilities { get; } = ProviderCapabilities.Static(
        InspectionOperation.Discovery, InspectionOperation.Metadata, InspectionOperation.Dependencies, InspectionOperation.VersionComparison);
    private string Group(string container)
    {
        if (!environment.ApprovedContainers.Contains(container, StringComparer.Ordinal) || !Guid.TryParse(container, out var id)
            || environment.Endpoint.TrimEnd('/') != "https://api.powerbi.com/v1.0/myorg") throw new UnauthorizedAccessException("Workspace is not approved.");
        return "groups/" + id.ToString("D");
    }
    public async Task<IReadOnlyList<RemoteReport>> DiscoverAsync(string container, CancellationToken token)
    {
        using var doc = await http.JsonAsync(Group(container) + "/reports", token);
        return doc.RootElement.GetProperty("value").EnumerateArray().Take(1000).Select(x => new RemoteReport(
            x.GetProperty("id").GetString()!, x.GetProperty("name").GetString()!,
            PowerBiPbipProvider.Text(x, "reportType") == "PaginatedReport" ? ReportFormat.RDL : ReportFormat.PBIX,
            PowerBiPbipProvider.Text(x, "datasetId"), null)).ToArray();
    }
    public async Task<InspectionResult> InspectAsync(string container, string reportId, ReportFormat format, CancellationToken token)
    {
        var group = Group(container);
        if (!Guid.TryParse(reportId, out var id)) throw new InvalidDataException("Invalid report identifier.");
        var b = new InspectionBuilder(nameof(PowerBiServiceProvider), Capabilities);
        using var doc = await http.JsonAsync(group + "/reports/" + id.ToString("D"), token);
        var item = b.Add("ReportMetadata", PowerBiPbipProvider.Text(doc.RootElement, "name"), doc.RootElement.GetRawText(), "json", "powerbi-service", "/reports/" + id);
        if (format != ReportFormat.RDL)
        {
            await AddOptional(group + "/reports/" + id + "/pages", "Page");
            if (Guid.TryParse(PowerBiPbipProvider.Text(doc.RootElement, "datasetId"), out var modelId))
            {
                b.Add("ExternalModel", "Shared semantic model", modelId.ToString("D"), "json", "powerbi-service", "/datasetId", item.Id, "Shared model reference");
                // A report grant does not authorize inspection of the model; require its explicit upstream configuration too.
                if (environment.ApprovedContainers.Contains(modelId.ToString("D"), StringComparer.Ordinal))
                {
                    await AddOptional(group + "/datasets/" + modelId + "/datasources", "DataSource");
                    await AddOptional(group + "/datasets/" + modelId + "/refreshes?$top=10", "RefreshHistory");
                }
                else b.Limitations.Add("Associated semantic model metadata was not authorized independently.");
            }
        }
        b.Limitations.Add("Power BI REST metadata only. Paginated page APIs may be unavailable. Fabric getDefinition requires write permissions and is disabled. Import an approved PBIP/RDL definition separately. No model measures or report-level calculations are assumed absent.");
        b.Limitations.Add("Catalog responses are bounded to 1000 entries; service pagination beyond that bound is not followed.");
        return b.Build("Power BI REST v1.0", false);

        async Task AddOptional(string route, string kind)
        {
            var bytes = await http.GetAsync(route, token, optional: true);
            if (bytes.Length == 0) { b.Limitations.Add(kind + " metadata unavailable with approved permissions."); return; }
            using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 64 });
            if (json.RootElement.TryGetProperty("value", out var values))
                foreach (var value in values.EnumerateArray().Take(1000))
                {
                    var name = PowerBiPbipProvider.Text(value, "displayName", PowerBiPbipProvider.Text(value, "name", kind));
                    b.Add(kind, name, value.GetRawText(), "json", "powerbi-service", route + "/" + b.Components.Count, item.Id);
                }
        }
    }
}
