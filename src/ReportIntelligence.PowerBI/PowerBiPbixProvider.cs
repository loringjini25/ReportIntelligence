using System.Text.Json;
using Microsoft.AnalysisServices.Tabular;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.PowerBI;

public sealed record DesktopModelConnection(string Id, string DisplayName, int Port, string DatabaseId, string ReportId);
public interface IDesktopModelReader
{
    IReadOnlyList<DesktopModelConnection> Discover(string reportId);
    Task<string> ReadModelAsync(DesktopModelConnection connection, CancellationToken token);
}

// Connections are explicitly registered from the supported external-tool/Modeling MCP discovery workflow.
// No process scraping, arbitrary connection strings, query execution or metadata save API is exposed.
public sealed class TomDesktopModelReader(IReadOnlyList<DesktopModelConnection> approved) : IDesktopModelReader
{
    public IReadOnlyList<DesktopModelConnection> Discover(string reportId) => approved.Where(x => x.ReportId == reportId).ToArray();
    public Task<string> ReadModelAsync(DesktopModelConnection connection, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!approved.Contains(connection) || connection.Port is < 1 or > 65535 || !Guid.TryParse(connection.DatabaseId, out _))
            throw new UnauthorizedAccessException("Desktop connection is not approved.");
        using var server = new Server();
        server.Connect($"Data Source=localhost:{connection.Port};Connect Timeout=10;Application Name=ReportIntelligence");
        var db = server.Databases.Cast<Database>().SingleOrDefault(x => x.ID == connection.DatabaseId) ?? throw new InvalidDataException("Selected Desktop model is unavailable.");
        var result = Microsoft.AnalysisServices.Tabular.JsonSerializer.SerializeObject(db.Model);
        if (result.Length > ReportInput.MaxTotalBytes) throw new InvalidDataException("Desktop metadata exceeds the limit.");
        server.Disconnect();
        return Task.FromResult(result);
    }
}

public sealed class PowerBiDesktopProvider(IDesktopModelReader reader)
{
    public IReadOnlyList<ProviderCapability> Capabilities { get; } = ProviderCapabilities.Static(InspectionOperation.Metadata, InspectionOperation.SemanticModel);
    public DesktopModelConnection Select(string reportId, string? connectionId)
    {
        var choices = reader.Discover(reportId);
        return choices.SingleOrDefault(x => x.Id == connectionId)
            ?? throw new InvalidDataException("Explicitly select an authorized Desktop connection; no instance is selected automatically.");
    }
    public async Task InspectAsync(string reportId, string? connectionId, InspectionBuilder builder, CancellationToken token)
    {
        var selected = Select(reportId, connectionId);
        using var json = JsonDocument.Parse(await reader.ReadModelAsync(selected, token), new JsonDocumentOptions { MaxDepth = 64 });
        PowerBiPbipProvider.ReadModelJson(json.RootElement, "desktop-model", builder);
        builder.Limitations.Add("Desktop TOM retrieves semantic metadata only. Visual layout and report-level measures require separate report definition evidence. The Desktop user must enforce upstream access.");
    }
}

public sealed class PowerBiPbixProvider(PowerBiPbipProvider imports, PowerBiDesktopProvider desktop) : IReportingProvider
{
    public string Name => nameof(PowerBiPbixProvider);
    public bool Accepts(ReportFormat format) => format == ReportFormat.PBIX;
    public IReadOnlyList<ProviderCapability> Capabilities { get; } = ProviderCapabilities.Static(InspectionOperation.Metadata, InspectionOperation.VersionComparison);
    public async Task<InspectionResult> InspectAsync(ReportInput input, CancellationToken token)
    {
        input.HashBinary(input.Entry);
        var b = new InspectionBuilder(Name, Capabilities);
        var hasDefinition = false;
        var live = false;
        if (input.DefinitionImport is { } import)
        {
            // A separate user-created PBIP copy; never convert or save the PBIX.
            var project = input.Reference(input.Entry, import);
            var imported = new ReportInput(new("import", Path.GetDirectoryName(project)!), Path.GetFileName(project), ReportFormat.PBIP);
            var parsed = await imports.InspectAsync(imported, token);
            input.IncludeImportedFingerprint(imported.Hash());
            b.Components.AddRange(parsed.Components); b.Dependencies.AddRange(parsed.Dependencies); b.Findings.AddRange(parsed.Findings);
            b.Limitations.AddRange(parsed.Limitations); b.CompleteKinds.UnionWith(parsed.CompleteKinds); hasDefinition = parsed.ReportDefinition;
        }
        if (input.DesktopConnectionId is { } connection)
        {
            await desktop.InspectAsync(input.ReportId ?? input.Relative(input.Entry), connection, b, token); live = true;
        }
        b.Limitations.Add("PBIX binary internals were not decoded. Interfaces: " + (hasDefinition ? "authorized PBIP import" : "no report definition")
            + "; " + (live ? "live read-only TOM metadata" : "no live model connection") + ". Runtime validation and rendering are unsupported.");
        if (!hasDefinition) b.Limitations.Add("Pages, visuals, filters, bookmarks and report-level measures are inaccessible. A thin report may still contain report-level calculations.");
        var result = b.Build("PBIX supported-interface investigation", hasDefinition, live);
        var conditional = new[] { InspectionOperation.Definition, InspectionOperation.Visuals, InspectionOperation.SemanticModel, InspectionOperation.Dependencies, InspectionOperation.StaticValidation };
        return result with { Capabilities = Capabilities.Select(c => conditional.Contains(c.Operation)
            ? c with { Supported = c.Operation == InspectionOperation.SemanticModel ? live || b.Components.Any(x => x.Kind == "SemanticModel") : hasDefinition,
                Detail = "Availability depends on the selected live model and authorized PBIP import; see inspection limitations." } : c).ToArray() };
    }
}
