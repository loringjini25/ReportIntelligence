using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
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
using ReportIntelligence.Repositories;
using ReportIntelligence.SqlServer;
using Xunit;

namespace ReportIntelligence.IntegrationTests;

public sealed partial class TechnicalWorkflowTests
{
    private static readonly string Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetrievesAuthorizedTechnicalEvidenceThroughBothTransports(bool stdio)
    {
        using var host = new Host();
        if (stdio) host.UseKestrel(0);
        using var http = host.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        string id;
        Guid snapshot;
        using (var scope = host.Services.CreateScope())
        {
            var engine = scope.ServiceProvider.GetRequiredService<TechnicalEngine>();
            var source = await Register(engine);
            id = await Select(engine, source, "GetDepartmentTotals");
            snapshot = await engine.InspectAsync(source, id, null, default);
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var env = StdioClientTransportOptions.GetDefaultEnvironmentVariables();
        env["Workspace__DemoToken"] = Token;
        env["REPORTINTELLIGENCE_MCP_PORT"] = http.BaseAddress!.Port.ToString(CultureInfo.InvariantCulture);
        IClientTransport transport = stdio
            ? new StdioClientTransport(new()
            {
                Command = "dotnet", Arguments = [Path.Combine(AppContext.BaseDirectory, "Bridge", "ReportIntelligence.McpStdio.dll"), "--environment-token"],
                InheritEnvironmentVariables = false, EnvironmentVariables = env
            })
            : new HttpClientTransport(new() { Endpoint = new Uri(http.BaseAddress!, "mcp"), TransportMode = HttpTransportMode.StreamableHttp }, http);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.True(ReadOnlyToolNames.All.SetEquals(tools.Select(x => x.Name)));
        var summary = await client.CallToolAsync("get_daily_summary", new Dictionary<string, object?> { ["timeZone"] = "UTC" }, cancellationToken: timeout.Token);
        Assert.NotEqual(true, summary.IsError);
        Assert.Contains("Awaiting manual implementation", summary.StructuredContent!.Value.GetRawText());
        Assert.DoesNotContain(tools, x => x.Name.Contains("execute", StringComparison.OrdinalIgnoreCase)
            || x.Name.Contains("run_approved_validation", StringComparison.Ordinal));
        var result = await client.CallToolAsync("get_database_object_definition", new Dictionary<string, object?>
        {
            ["objectId"] = id, ["versionId"] = snapshot
        }, cancellationToken: timeout.Token);
        Assert.NotEqual(true, result.IsError);
        Assert.Contains("SUM(Amount)", result.StructuredContent!.Value.GetRawText());
        Assert.Contains("@Period", result.StructuredContent!.Value.GetRawText());
        var browser = await http.GetStringAsync($"/technical-evidence/{id}/{snapshot}");
        Assert.Contains("Technical snapshot", await http.GetStringAsync($"/technical-compare?id={id}&before={snapshot}&otherId={id}&after={snapshot}"));
        Assert.Contains("SUM(Amount)", browser);
        Assert.Contains("Dependency Explorer", await http.GetStringAsync("/dependency-explorer"));
    }

    [Fact]
    public async Task SharedProcedureImpactTraversesAllThreeAuthorizedReportFormatsAndKeepsHistory()
    {
        using var fixture = new TemporaryDirectory();
        var samples = Path.Combine(AppContext.BaseDirectory, "Samples", "Investigation");
        foreach (var path in Directory.EnumerateFiles(samples, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(fixture.Path, "reports", Path.GetRelativePath(samples, path));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(path, copy);
        }
        var rdl = Path.Combine(fixture.Path, "reports", "UnitTotals.rdl");
        var text = await File.ReadAllTextAsync(rdl);
        var updated = text.Replace("SELECT Department, Amount FROM demo.DepartmentSales WHERE Department IN (@Departments)",
            "EXEC demo.GetDepartmentTotals @Period=1", StringComparison.Ordinal);
        Assert.NotEqual(text, updated);
        await File.WriteAllTextAsync(rdl, updated);
        var model = Path.Combine(fixture.Path, "reports", "UnitMetrics.SemanticModel", "definition", "tables", "Units.tmdl");
        var modelText = await File.ReadAllTextAsync(model);
        // The synthetic M reference is read as code, with no external endpoint contacted.
        modelText = modelText.Replace("Source = #table(", "Source = Value.NativeQuery(Sql.Database(\"synthetic\", \"fixture\"), \"EXEC demo.GetDepartmentTotals @Period=1\"),\n\t\t\t\t\tUnused = #table(", StringComparison.Ordinal);
        await File.WriteAllTextAsync(model, modelText);
        await File.WriteAllBytesAsync(Path.Combine(fixture.Path, "reports", "Imported.pbix"), new byte[] { 1, 2, 3 });
        var before = HashFiles(fixture.Path);
        using var host = new Host(fixture.Path, new AiTeamsFixture("The SQL stored procedure demo.GetDepartmentTotals needs a revenue calculation change."));
        using var http = host.CreateClient();
        using var scope = host.Services.CreateScope();
        var reports = scope.ServiceProvider.GetRequiredService<ReportingEngine>();
        var source = await reports.RegisterSourceAsync("Synthetic files", SourceKind.Directory, "technical-tests", "reports", "Development", "", "", true, [], default);
        var items = await reports.DiscoverAsync(source.Id, default);
        Assert.Equal(3, items.Count);
        var pbix = items.Single(x => x.Format == ReportFormat.PBIX);
        await reports.UpdateReportAsync(pbix.Id, "Imported PBIX", "", [], "UnitMetrics.pbip", null, default);

        var engine = scope.ServiceProvider.GetRequiredService<TechnicalEngine>();
        var database = await Register(engine);
        foreach (var report in items)
        {
            await reports.InspectAsync(report.Id, "fixture", null, default);
            await engine.AssociateAsync(database, report.Id, default);
        }
        var id = await Select(engine, database, "GetDepartmentTotals");
        var view = await Select(engine, database, "UnitSales");
        var package = await Select(engine, database, "REPORTING", "PACKAGE BODY");
        var sales = await Select(engine, database, "SALES");
        var v1 = await engine.InspectAsync(database, id, null, default);
        await engine.InspectAsync(database, view, null, default);
        var packageVersion = await engine.InspectAsync(database, package, null, default);
        await engine.InspectAsync(database, sales, null, default);

        var impact = await engine.GraphAsync(id, null, true, null, "Report", null, 0, default);
        Assert.Equal(3, impact.Paths.Items.Select(x => x.Node.Format).Distinct().Count());
        Assert.All(impact.Paths.Items, x => Assert.True(x.Edges.Count >= 2));
        var oracle = await engine.GraphAsync(package, packageVersion, false, null, null, null, 0, default);
        Assert.Contains(oracle.Paths.Items, x => x.Node.Name == "SALES");
        scope.ServiceProvider.GetRequiredService<ReportIntelligence.AI.AiOptions>().SourceClassifications[source.Id.ToString("D")] = DataClassification.Synthetic;
        var request = await ImportAiRequest(scope.ServiceProvider, items.Single(x => x.Format == ReportFormat.RDL).Id);
        var ai = scope.ServiceProvider.GetRequiredService<AiInvestigations>();
        var needsDetails = (await ai.StartAsync(request.Id, AiScope.Sql, null, "mock", default))!;
        Assert.True(await ai.ProcessNextAsync(default));
        Assert.Equal(AiRunState.NeedsClarification, (await ai.ResultsAsync(needsDetails.Id, default))!.Run.State);
        Assert.True(await ai.SaveRuleAsync(new(null, 0, request.ReportId!, null, id, "Revenue total", "Apply the synthetic gross revenue adjustment.",
            "SUM(Amount * 1.05)", null, null, true, "Fixture approval", DataClassification.Synthetic), default));
        var aiRun = (await ai.StartAsync(request.Id, AiScope.Sql, null, "mock", default))!;
        Assert.True(await ai.ProcessNextAsync(default));
        var aiResult = (await ai.ResultsAsync(aiRun.Id, default))!;
        Assert.True(aiResult.Run.State == AiRunState.PendingReview, $"{aiResult.Run.State} {aiResult.Run.Stage} {aiResult.Run.Issue}");
        var aiChange = Assert.Single(aiResult.Recommendation!.Changes);
        Assert.Contains("SUM(Amount * 1.05)", aiChange.Replacement);
        Assert.NotEmpty(aiChange.DependencyEvidenceIds);
        var v2 = await engine.InspectAsync(database, id, "v2", default);
        var diff = await engine.CompareAsync(id, v1, id, v2, 0, default);
        Assert.NotNull(diff);
        Assert.NotEqual(diff.Before.Hash, diff.After.Hash);
        Assert.Contains("SUM(Amount * 1.05)", diff.AfterCode);
        Assert.True((await ai.ResultsAsync(aiRun.Id, default))!.Run.Outdated);
        Assert.Equal(before, HashFiles(fixture.Path));
        Assert.Contains("PACKAGE BODY", (await engine.DefinitionAsync(package, packageVersion, 0, 0, default))!.Code);
    }

    [Fact]
    public async Task GrantIsolationAndRevocationHideSnapshotsSearchTotalsAndGraphTargets()
    {
        using var host = new Host();
        using var http = host.CreateClient();
        using var scope = host.Services.CreateScope();
        var engine = scope.ServiceProvider.GetRequiredService<TechnicalEngine>();
        var db = scope.ServiceProvider.GetRequiredService<WorkspaceDb>();
        var database = await Register(engine);
        var procedure = await Select(engine, database, "GetDepartmentTotals");
        var view = await Select(engine, database, "UnitSales");
        var version = await engine.InspectAsync(database, procedure, null, default);
        await engine.InspectAsync(database, view, null, default);
        var grant = await db.ResourceGrants.SingleAsync(x => x.Kind == WorkspaceResourceKind.TechnicalObject && x.ResourceId == view);
        db.ResourceGrants.Remove(grant);
        await db.SaveChangesAsync();
        var graph = await engine.GraphAsync(procedure, version, false, null, null, null, 0, default);
        Assert.DoesNotContain("UnitSales", JsonSerializer.Serialize(graph));
        Assert.DoesNotContain((await engine.ObjectsAsync(database, "UnitSales", null, 0, default)).Items, x => x.Id == view);
        await engine.SetEnabledAsync(database, false, default);
        Assert.Null(await engine.DefinitionAsync(procedure, version, 0, 0, default));
        Assert.Null((await engine.GraphAsync(procedure, version, true, null, null, null, 0, default)).Root);
        Assert.Empty((await engine.VersionsAsync(procedure, 0, default)).Items);
        // Synthetic grants belong to the demo tenant. A signed-in non-demo identity requires its own grants.
        var isolated = new TechnicalEngine(db, new OtherTenant(), new(false), scope.ServiceProvider.GetRequiredService<WorkspaceGrants>(),
            scope.ServiceProvider.GetRequiredService<TechnicalConfiguration>(), scope.ServiceProvider.GetServices<ITechnicalProvider>(),
            scope.ServiceProvider.GetRequiredService<ReportingEngine>(), TimeProvider.System);
        Assert.Empty((await isolated.SourcesAsync(false, 0, default)).Items);
    }

    [Fact]
    public async Task BrowserRegistrationRequiresAntiforgeryAndUsesOperatorProfile()
    {
        using var host = new Host();
        using var http = host.CreateClient(new() { AllowAutoRedirect = false });
        var html = await http.GetStringAsync("/database-connections");
        var token = System.Text.RegularExpressions.Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]+value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(token);
        async Task<HttpStatusCode> RegisterBrowser(string profile, string? csrf)
        {
            var data = new Dictionary<string, string> { ["name"] = "Synthetic", ["profileId"] = profile, ["environment"] = "Development" };
            if (csrf is not null) data["__RequestVerificationToken"] = csrf;
            using var response = await http.PostAsync("/technical/register", new FormUrlEncodedContent(data));
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.BadRequest, await RegisterBrowser("synthetic-database", null));
        Assert.Equal(HttpStatusCode.NotFound, await RegisterBrowser("arbitrary", token));
        Assert.Equal(HttpStatusCode.Redirect, await RegisterBrowser("synthetic-database", token));
    }

    [Fact]
    public async Task GitReadsCommittedVersionsAndPreservesBranchAndDirtyWorkingCopy()
    {
        using var fixture = new TemporaryDirectory();
        var name = OperatingSystem.IsWindows() ? "git.exe" : "git";
        var git = Assert.IsType<string>((Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator)
            .Where(Path.IsPathFullyQualified).Select(directory => Path.Combine(directory, name)).FirstOrDefault(File.Exists));
        var beforeCode = "SELECT 1 AS Total;";
        var afterCode = "SELECT 2 AS Total;";
        await FixtureGit("init", "-b", "approved");
        Directory.CreateDirectory(Path.Combine(fixture.Path, "src"));
        var file = Path.Combine(fixture.Path, "src", "report.sql");
        await File.WriteAllTextAsync(file, beforeCode);
        await FixtureGit("add", "--", "src/report.sql");
        await FixtureGit("-c", "user.name=Fixture", "-c", "user.email=fixture@example.test", "commit", "-m", "initial");
        var first = (await FixtureGit("rev-parse", "HEAD")).Trim();
        await File.WriteAllTextAsync(file, afterCode);
        await FixtureGit("add", "--", "src/report.sql");
        await FixtureGit("-c", "user.name=Fixture", "-c", "user.email=fixture@example.test", "commit", "-m", "second");
        await File.WriteAllTextAsync(file, "dirty working copy");
        var snapshot = HashFiles(fixture.Path);
        var provider = new RepositoryInvestigationProvider();
        var profile = new TechnicalProfile { Kind = TechnicalKind.Git, Endpoint = fixture.Path, Executable = git, Scopes = ["src"], Revision = "approved" };
        var entry = Assert.Single(await provider.DiscoverAsync(profile, default));
        var older = await provider.InspectAsync(profile, entry, first, default);
        var latest = await provider.InspectAsync(profile, entry, null, default);
        Assert.Equal(beforeCode, older.Definition);
        Assert.Equal(afterCode, latest.Definition);
        Assert.Equal(2, latest.Properties.Count(p => p.Category == "Commit"));
        Assert.Equal(snapshot, HashFiles(fixture.Path));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => provider.InspectAsync(profile, entry with { Key = "../secret.sql" }, null, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => provider.InspectAsync(profile, entry, "--help", default));
        await File.AppendAllTextAsync(Path.Combine(fixture.Path, ".git", "config"), "\n[include]\n\tpath = ../external-config\n");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => provider.DiscoverAsync(profile, default));

        async Task<string> FixtureGit(params string[] args)
        {
            var start = new ProcessStartInfo(git) { WorkingDirectory = fixture.Path, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var proc = Process.Start(start)!;
            var output = proc.StandardOutput.ReadToEndAsync();
            var errors = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            Assert.True(proc.ExitCode == 0, await errors);
            return await output;
        }
    }

    [Fact]
    public async Task TeamsRequestPinsTechnicalEvidenceAndVersionChangeMarksItOutdated()
    {
        using var host = new Host(graph: new TechnicalTeamsFixture());
        using var http = host.CreateClient();
        using var scope = host.Services.CreateScope();
        var engine = scope.ServiceProvider.GetRequiredService<TechnicalEngine>();
        var database = await Register(engine);
        var id = await Select(engine, database, "GetDepartmentTotals");
        var captured = await engine.InspectAsync(database, id, null, default);
        var admin = scope.ServiceProvider.GetRequiredService<TeamsAdministration>();
        await admin.ConnectAsync(TeamsConnectionKind.Demo, "Synthetic", null, default);
        var account = Assert.Single(await admin.AccountsAsync(default));
        Assert.True(await admin.SelectAsync(account.Id, "Chat//technical-test", 30, 15, false, default));
        var read = scope.ServiceProvider.GetRequiredService<ITeamsRead>();
        var conversation = Assert.Single((await read.ConversationsAsync(0, 10, default)).Items);
        Assert.Equal("Succeeded", (await scope.ServiceProvider.GetRequiredService<TeamsSync>().ManualAsync(conversation.Id, default)).State);
        var db = scope.ServiceProvider.GetRequiredService<WorkspaceDb>();
        var link = Assert.Single(await db.RequestTechnicalEvidence.ToListAsync());
        Assert.Equal(captured, link.SnapshotId);
        var attached = await engine.RequestAsync(link.RequestId, 0, default);
        Assert.Equal(id, Assert.Single(attached!.Evidence.Items).Id);
        await engine.InspectAsync(database, id, "v2", default);
        Assert.True((await engine.RequestAsync(link.RequestId, 0, default))!.PotentiallyOutdated);
    }

    [Fact]
    public void ParsedSqlDistinguishesCatalogReferencesFromDynamicAndExternalReferences()
    {
        var refs = SqlReferences.Parse("""
            CREATE PROCEDURE demo.RunReport AS
            BEGIN
              SELECT a.Amount FROM finance.Accounts a JOIN remote.main.sales.Invoice i ON i.Id=a.Id;
              EXEC demo.NextStep;
              EXEC sp_executesql N'SELECT * FROM private.NotAnInspectedObject';
            END
            """);
        Assert.Contains(refs, x => x.Scope == "finance" && x.Name == "Accounts" && x.Resolution == Resolution.Parsed);
        Assert.Contains(refs, x => x.Scope == "demo" && x.Name == "NextStep");
        Assert.Contains(refs, x => x.Resolution == Resolution.External);
        Assert.Contains(refs, x => x.Resolution == Resolution.Dynamic);
        Assert.DoesNotContain(refs, x => x.Name == "NotAnInspectedObject");
    }

    private static async Task<Guid> Register(TechnicalEngine engine)
    {
        var source = await engine.RegisterAsync("synthetic-database", "Acceptance metadata", "Development", null, null, default);
        await engine.DiscoverAsync(source, false, default);
        return source;
    }

    private static async Task<string> Select(TechnicalEngine engine, Guid source, string name, string? kind = null)
    {
        var list = await engine.ListObjectsAsync(source, name, null, 0, true, default);
        var item = Assert.Single(list.Items, x => x.Name == name && (kind is null || x.Kind == kind));
        await engine.SelectAsync(source, item.Id, true, default);
        return item.Id;
    }

    private static string[] HashFiles(string path) => Directory.GetFiles(path, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(x => x + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(x)))).ToArray();

    private sealed class OtherTenant : IWorkspaceIdentity
    {
        public WorkspaceSubject? Subject { get; } = new(Guid.NewGuid(), Guid.NewGuid());
    }

    private sealed class TechnicalTeamsFixture : ITeamsGraph
    {
        public Task<IReadOnlyList<TeamsSource>> DiscoverAsync(string token, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TeamsSource>>([new(TeamsKind.Chat, "technical-test", "Synthetic reporting")]);
        public Task<TeamsBatch> ReadAsync(TeamsSource source, string token, DateTimeOffset historyStart,
            DateTimeOffset? checkpoint, CancellationToken cancellationToken)
        {
            var now = DateTimeOffset.UtcNow;
            return Task.FromResult(new TeamsBatch([new("phase5", null, "Fixture analyst", now, now, null,
                "The subtotal returned by demo.GetDepartmentTotals is incorrect.", null, [])], now));
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ReportIntelligence-technical-" + Guid.NewGuid().ToString("N"));
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            foreach (var file in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
                if (File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly))
                    File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
            Directory.Delete(Path, recursive: true);
        }
    }

    private sealed class Host(string? root = null, ITeamsGraph? graph = null) : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [HostDefaults.EnvironmentKey] = "Testing", ["Workspace:Synthetic"] = "true", ["Workspace:DemoToken"] = Token, ["AI:PollSeconds"] = "0",
                ["Reporting:Roots:0:Id"] = "technical-tests", ["Reporting:Roots:0:Path"] = root ?? Path.GetTempPath()
            }));
            return base.CreateHost(builder);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.ConfigureServices(services =>
        {
            if (graph is not null)
            {
                services.RemoveAll<ITeamsGraph>();
                services.AddSingleton(graph);
            }
        });
    }
}
