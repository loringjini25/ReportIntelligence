using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Client;
using ReportIntelligence.Application;
using ReportIntelligence.Core;
using ReportIntelligence.Data;
using ReportIntelligence.Reporting;
using Xunit;

namespace ReportIntelligence.IntegrationTests;

public sealed class ReportingWorkflowTests
{
    private static readonly string Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActualPbipAndRdlEvidenceFlowsThroughHttpAndProcessStdio(bool stdio)
    {
        using var host = new Host(); if (stdio) host.UseKestrel(0);
        using var http = host.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        var registered = await Register(host, "Investigation", SourceKind.Directory, recursive: true);
        var pbip = registered.Single(x => x.Format == ReportFormat.PBIP); var rdl = registered.Single(x => x.Format == ReportFormat.RDL);
        var beforeHashes = HashSources();
        Guid p, r;
        using (var scope = host.Services.CreateScope())
        {
            var engine = scope.ServiceProvider.GetRequiredService<ReportingEngine>();
            p = await engine.InspectAsync(pbip.Id, "development-v1", null, default);
            r = await engine.InspectAsync(rdl.Id, "development-v1", null, default);
        }
        IClientTransport transport;
        if (stdio)
        {
            var env = StdioClientTransportOptions.GetDefaultEnvironmentVariables(); env["Workspace__DemoToken"] = Token;
            env["REPORTINTELLIGENCE_MCP_PORT"] = http.BaseAddress!.Port.ToString(CultureInfo.InvariantCulture);
            transport = new StdioClientTransport(new() { Command = "dotnet", Arguments = [Path.Combine(AppContext.BaseDirectory, "Bridge", "ReportIntelligence.McpStdio.dll"), "--environment-token"], InheritEnvironmentVariables = false, EnvironmentVariables = env });
        }
        else transport = new HttpClientTransport(new() { Endpoint = new Uri(http.BaseAddress!, "mcp"), TransportMode = HttpTransportMode.StreamableHttp }, http);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        Assert.Equal(ReadOnlyToolNames.All.Order(StringComparer.Ordinal),
            (await client.ListToolsAsync(cancellationToken: timeout.Token)).Select(x => x.Name).Order(StringComparer.Ordinal));
        var measure = await Call("get_report_components", new() { ["reportId"] = pbip.Id, ["snapshotId"] = p, ["kind"] = "Measure" });
        Assert.Contains("Occupancy %", measure.GetRawText()); Assert.Contains("DIVIDE", measure.GetRawText());
        var component = measure.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("name").GetString() == "Occupancy %");
        Assert.Contains("DIVIDE", (await Call("get_report_source_evidence", new() { ["reportId"] = pbip.Id, ["snapshotId"] = p, ["componentId"] = component.GetProperty("id").GetString() })).GetRawText());
        var query = await Call("get_report_components", new() { ["reportId"] = rdl.Id, ["snapshotId"] = r, ["kind"] = "Query" });
        Assert.Contains("SELECT Department, Amount", query.GetRawText());
        var parameters = await Call("get_report_components", new() { ["reportId"] = rdl.Id, ["snapshotId"] = r, ["kind"] = "Parameter" });
        Assert.Equal(2, parameters.GetProperty("items").GetArrayLength());
        Assert.Contains("AsOfDate", parameters.GetRawText());
        Assert.Contains("PowerBiPbipProvider", (await Call("get_report_capabilities", new() { ["reportId"] = pbip.Id, ["snapshotId"] = p })).GetRawText());
        Assert.Contains(pbip.Id, (await Call("search_reports", new())).GetRawText());
        Assert.Equal(beforeHashes, HashSources());
        var dashboard = await http.GetStringAsync($"/report-explorer/{pbip.Id}?snapshotId={p}&kind=Measure");
        Assert.Contains("Occupancy %", dashboard); Assert.Contains("Inspection limitations", dashboard);
        Assert.Contains("Report Sources", await http.GetStringAsync("/report-sources"));
        using var unauthorizedHttp = host.CreateClient();
        using var denied = await unauthorizedHttp.PostAsync("/mcp", new StringContent("{}", System.Text.Encoding.UTF8, "application/json")); Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        async Task<JsonElement> Call(string name, Dictionary<string, object?> arguments)
        {
            var result = await client.CallToolAsync(name, arguments, cancellationToken: timeout.Token);
            Assert.NotEqual(true, result.IsError); return result.StructuredContent!.Value;
        }
    }

    [Fact]
    public async Task SourceRegistrationUsesAntiforgeryAndRejectsUnapprovedRoots()
    {
        using var host = new Host(); using var http = host.CreateClient();
        var html = await http.GetStringAsync("/report-sources");
        var token = System.Text.RegularExpressions.Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]+value=\"([^\"]+)\"").Groups[1].Value;
        using var missing = await http.PostAsync("/report-sources", new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var rejected = await http.PostAsync("/report-sources", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["name"] = "Private", ["rootId"] = "not-approved", ["location"] = "../private", ["environment"] = "Test", ["kind"] = "Directory", ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        using var registered = await http.PostAsync("/report-sources", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["name"] = "Synthetic", ["rootId"] = "synthetic", ["location"] = "Investigation", ["environment"] = "Test", ["kind"] = "Directory", ["__RequestVerificationToken"] = token }));
        registered.EnsureSuccessStatusCode();
        using var scope = host.Services.CreateScope();
        Assert.Single(await scope.ServiceProvider.GetRequiredService<WorkspaceDb>().ReportSources.ToListAsync());
    }

    [Fact]
    public async Task SnapshotComparisonDetectsExactExpressionAndPreservesImmutableHistory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ReportIntelligence-versions-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var first = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Samples/Investigation/UnitTotals.rdl"));
            await File.WriteAllTextAsync(Path.Combine(directory, "Report.rdl"), first);
            using var host = new Host(directory); using var http = host.CreateClient();
            var report = Assert.Single(await Register(host, "Report.rdl", SourceKind.RdlFile, "versions"));
            Guid a, z;
            using (var scope = host.Services.CreateScope()) a = await scope.ServiceProvider.GetRequiredService<ReportingEngine>().InspectAsync(report.Id, "v1", null, default);
            await File.WriteAllTextAsync(Path.Combine(directory, "Report.rdl"), first.Replace("Sum(Fields!Amount.Value, \"DepartmentSales\")", "Sum(Fields!Amount.Value, \"DepartmentGroup\")"));
            using (var scope = host.Services.CreateScope())
            {
                var engine = scope.ServiceProvider.GetRequiredService<ReportingEngine>(); z = await engine.InspectAsync(report.Id, "v2", null, default);
                var comparison = await engine.CompareAsync(report.Id, a, report.Id, z, 0, 10, default);
                var change = Assert.Single(comparison!.Changes.Items, x => x.Kind == "Expression");
                Assert.Equal("Modified", change.Change); Assert.Contains("DepartmentSales", change.Before); Assert.Contains("DepartmentGroup", change.After);
                var db = scope.ServiceProvider.GetRequiredService<WorkspaceDb>();
                Assert.Equal(2, await db.ReportSnapshots.CountAsync());
                Assert.NotEqual((await db.ReportSnapshots.FindAsync(a))!.Hash, (await db.ReportSnapshots.FindAsync(z))!.Hash);
                db.ReportSnapshots.Remove((await db.ReportSnapshots.FindAsync(a))!);
                await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task TenantSnapshotAndComponentGrantsApplyBeforeSearchAndComparison()
    {
        using var host = new Host(); using var http = host.CreateClient();
        var row = Assert.Single(await Register(host, "Investigation/UnitMetrics.pbip", SourceKind.PbipProject));
        Guid snapshot;
        using (var scope = host.Services.CreateScope()) snapshot = await scope.ServiceProvider.GetRequiredService<ReportingEngine>().InspectAsync(row.Id, "v1", null, default);
        using var securityScope = host.Services.CreateScope(); var db = securityScope.ServiceProvider.GetRequiredService<WorkspaceDb>();
        var tenant = Guid.NewGuid(); var user = Guid.NewGuid();
        var source = await db.ReportSources.FindAsync(row.SourceId);
        // Copy synthetic evidence into an isolated tenant to exercise non-demo authorization against the same database provider.
        var tenantSource = new ReportSource { TenantId = tenant, Name = "Test", RootId = "synthetic", Location = "Investigation", Kind = SourceKind.Directory, Environment = "Test" };
        db.ReportSources.Add(tenantSource); db.ReportSourceGrants.Add(new() { SourceId = tenantSource.Id, TenantId = tenant, ObjectId = user });
        var tenantReport = new RegisteredReportRow { Id = "tenant-report", TenantId = tenant, SourceId = tenantSource.Id, Name = "Private", Format = row.Format, RelativePath = row.RelativePath };
        db.RegisteredReports.Add(tenantReport);
        var original = (await db.ReportSnapshots.FindAsync(snapshot))!;
        var ts = new ReportSnapshot { TenantId = tenant, ReportId = tenantReport.Id, Version = "v1", Hash = original.Hash, Provider = original.Provider,
            SchemaVersion = original.SchemaVersion, EvidenceJson = original.EvidenceJson, InspectedAt = original.InspectedAt };
        db.ReportSnapshots.Add(ts); tenantReport.CurrentSnapshotId = ts.Id; await db.SaveChangesAsync();
        var identity = new TestIdentity(new(tenant, user));
        var engine = new ReportingEngine(db, identity, new(false), new DenyAccess(), securityScope.ServiceProvider.GetRequiredService<ReportingConfiguration>(), [], TimeProvider.System, []);
        Assert.Empty((await engine.SearchAsync("Private", 0, 10, default)).Items);
        Add(WorkspaceResourceKind.Report, tenantReport.Id); await db.SaveChangesAsync();
        Assert.Null(await engine.OverviewAsync(tenantReport.Id, ts.Id, default));
        Add(WorkspaceResourceKind.Snapshot, ts.Id.ToString("N")); await db.SaveChangesAsync();
        Assert.NotNull(await engine.OverviewAsync(tenantReport.Id, ts.Id, default));
        Assert.Empty((await engine.ComponentsAsync(tenantReport.Id, ts.Id, null, null, 0, 10, default)).Items);
        var measure = JsonSerializer.Deserialize<InspectionResult>(ts.EvidenceJson)!.Components.First(x => x.Kind == "Measure");
        Add(WorkspaceResourceKind.Component, measure.Id); await db.SaveChangesAsync();
        Assert.Single((await engine.ComponentsAsync(tenantReport.Id, ts.Id, null, null, 0, 10, default)).Items);
        Assert.Null(await engine.CodeAsync(tenantReport.Id, snapshot, measure.Id, 0, default));
        Assert.Null(await engine.CompareAsync(tenantReport.Id, ts.Id, row.Id, snapshot, 0, 10, default));
        identity.Subject = new(Guid.NewGuid(), user);
        Assert.Empty((await engine.SearchAsync(null, 0, 10, default)).Items); Assert.Null(await engine.CodeAsync(tenantReport.Id, ts.Id, measure.Id, 0, default));

        void Add(WorkspaceResourceKind kind, string id) => db.ResourceGrants.Add(new() { TenantId = tenant, ObjectId = user, Kind = kind, ResourceId = id });
    }

    [Fact]
    public async Task TeamsMatchingAttachesActualSnapshotEvidenceAndSourceChangesMarkInvestigationStale()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ReportIntelligence-teams-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "UnitTotals.rdl");
            await File.WriteAllTextAsync(source, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Samples/Investigation/UnitTotals.rdl")));
            using var host = new Host(directory, new ReportingGraph()); using var http = host.CreateClient();
            var report = Assert.Single(await Register(host, "UnitTotals.rdl", SourceKind.RdlFile, "versions"));
            Guid snapshot;
            using (var scope = host.Services.CreateScope())
            {
                var engine = scope.ServiceProvider.GetRequiredService<ReportingEngine>(); snapshot = await engine.InspectAsync(report.Id, "v1", null, default);
                var admin = scope.ServiceProvider.GetRequiredService<TeamsAdministration>();
                await admin.ConnectAsync(TeamsConnectionKind.Demo, "Synthetic", null, default);
                var account = Assert.Single(await admin.AccountsAsync(default));
                Assert.True(await admin.SelectAsync(account.Id, "Chat//investigation-test", 30, 15, false, default));
            }
            string requestId;
            using (var scope = host.Services.CreateScope())
            {
                var read = scope.ServiceProvider.GetRequiredService<ITeamsRead>(); var conversation = Assert.Single((await read.ConversationsAsync(0, 10, default)).Items);
                Assert.Equal("Succeeded", (await scope.ServiceProvider.GetRequiredService<TeamsSync>().ManualAsync(conversation.Id, default)).State);
                var db = scope.ServiceProvider.GetRequiredService<WorkspaceDb>();
                var association = (await db.RequestComponentAssociations.ToListAsync()).First(x => x.ReportId == report.Id);
                requestId = association.RequestId; Assert.Equal(snapshot, association.SnapshotId);
                var evidence = await scope.ServiceProvider.GetRequiredService<ReportingEngine>().RequestEvidenceAsync(requestId, 0, 10, default);
                Assert.Contains(evidence.Items, x => x.SnapshotId == snapshot);
                Assert.False((await scope.ServiceProvider.GetRequiredService<IInvestigationReader>().FindAsync(requestId, default))!.PotentiallyOutdated);
            }
            await File.WriteAllTextAsync(source, (await File.ReadAllTextAsync(source)).Replace("Sum(Fields!Amount.Value", "Count(Fields!Amount.Value"));
            using (var scope = host.Services.CreateScope())
            {
                await scope.ServiceProvider.GetRequiredService<ReportingEngine>().InspectAsync(report.Id, "v2", null, default);
                Assert.True((await scope.ServiceProvider.GetRequiredService<IInvestigationReader>().FindAsync(requestId, default))!.PotentiallyOutdated);
                Assert.Equal(ReviewOutcome.Conflict, await scope.ServiceProvider.GetRequiredService<IReviewWorkflow>().RecordAsync(requestId, 0, ReviewDecision.Approve, "test", default));
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task SsrsProjectDiscoversOnlyDeclaredRdlFiles()
    {
        using var host = new Host(); using var http = host.CreateClient();
        var rows = await Register(host, "Investigation/UnitTotals.rptproj", SourceKind.SsrsProject);
        Assert.Equal("UnitTotals", Assert.Single(rows).Name);
    }

    private static async Task<IReadOnlyList<RegisteredReportRow>> Register(Host host, string path, SourceKind kind, string root = "synthetic", bool recursive = false)
    {
        using var scope = host.Services.CreateScope(); var engine = scope.ServiceProvider.GetRequiredService<ReportingEngine>();
        var source = await engine.RegisterSourceAsync("Acceptance fixture", kind, root, path, "Development", "Synthetic", "Test", recursive, [], default);
        return await engine.DiscoverAsync(source.Id, default);
    }
    private static string[] HashSources() => Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Samples/Investigation"), "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(x => x + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(x)))).ToArray();
    private sealed class TestIdentity(WorkspaceSubject subject) : IWorkspaceIdentity { public WorkspaceSubject? Subject { get; set; } = subject; }
    private sealed class DenyAccess : IReportAccess
    {
        public Task<bool> CanReadReportAsync(string id, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<IReadOnlySet<string>> ReportIdsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
    }
    private sealed class Host(string? versions = null, ITeamsGraph? graph = null) : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>
            { [HostDefaults.EnvironmentKey] = "Testing", ["Workspace:Synthetic"] = "true", ["Workspace:DemoToken"] = Token,
                ["Reporting:Roots:0:Id"] = "versions", ["Reporting:Roots:0:Path"] = versions ?? Path.GetTempPath() }));
            return base.CreateHost(builder);
        }
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.ConfigureServices(services =>
        { if (graph is not null) { services.RemoveAll<ITeamsGraph>(); services.AddSingleton(graph); } });
    }
    private sealed class ReportingGraph : ITeamsGraph
    {
        public Task<IReadOnlyList<TeamsSource>> DiscoverAsync(string token, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TeamsSource>>([new(TeamsKind.Chat, "investigation-test", "Synthetic investigation")]);
        public Task<TeamsBatch> ReadAsync(TeamsSource source, string token, DateTimeOffset historyStart, DateTimeOffset? checkpoint, CancellationToken cancellationToken)
        {
            var now = DateTimeOffset.UtcNow;
            return Task.FromResult(new TeamsBatch([new("test-1", null, "Synthetic analyst", now, now, null, "UnitTotals subtotal is incorrect in DepartmentSales", null, [])], now));
        }
    }
}
