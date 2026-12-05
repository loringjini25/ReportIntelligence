using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml;
using ReportIntelligence.Core;
using ReportIntelligence.PowerBI;
using ReportIntelligence.Reporting;
using ReportIntelligence.SSRS;
using Xunit;

namespace ReportIntelligence.UnitTests;

public sealed class ReportingProviderTests
{
    private static string Samples => Path.Combine(AppContext.BaseDirectory, "Samples");
    private static ReportInput Project() => new(new("synthetic", Samples), "Investigation/UnitMetrics.pbip", ReportFormat.PBIP);

    [Fact]
    public async Task PbipResolvesActualPbirAndTmdlWithMultilineMeasuresAndOwnership()
    {
        var input = Project(); var result = await new PowerBiPbipProvider().InspectAsync(input, default);
        Assert.Equal(2, result.Components.Count(x => x.Kind == "Page"));
        Assert.Equal(2, result.Components.Count(x => x.Kind == "Visual"));
        var measure = Assert.Single(result.Components, x => x.Kind == "Measure" && x.Name == "Occupancy %");
        Assert.Contains("DIVIDE(", measure.Definition); Assert.Contains("[Total Units]", measure.Definition);
        Assert.Equal("Local model", measure.Ownership);
        Assert.Single(result.Components, x => x.Kind == "Relationship" && x.Definition.Contains("fromColumn"));
        Assert.Contains(result.Components, x => x.Kind == "Partition" && x.Definition.Contains("#table"));
        Assert.Contains(result.Components, x => x.Kind == "FieldReference" && x.Definition.Contains("Occupancy %"));
        Assert.Contains(result.Components, x => x.Kind == "ReportMeasure" && x.Ownership == "Report-level");
        Assert.Contains(result.Components, x => x.Kind == "Filter");
        Assert.All(result.Components.Where(x => x.Kind == "Visual"), x => Assert.NotNull(x.ParentId));
        Assert.DoesNotContain(result.Limitations, x => x.Contains("could not be deserialized"));
        Assert.Equal(64, input.Hash().Length);
    }

    [Fact]
    public async Task ThinReportKeepsReportMeasuresWhenRemoteModelIsUnavailable()
    {
        using var fixture = new Fixture();
        fixture.CopyProject();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "Investigation/UnitMetrics.Report/definition.pbir"),
            """{"version":"4.0","datasetReference":{"byConnection":{"connectionString":"Data Source=powerbi://synthetic"}}}""");
        var result = await new PowerBiPbipProvider().InspectAsync(fixture.Input("Investigation/UnitMetrics.pbip", ReportFormat.PBIP), default);
        Assert.Contains(result.Components, x => x.Kind == "ReportMeasure");
        Assert.DoesNotContain(result.Components, x => x.Kind == "Measure");
        Assert.Contains(result.Components, x => x.Kind == "ExternalModel");
        Assert.DoesNotContain("Measure", result.CompleteKinds);
    }

    [Theory]
    [InlineData("project")]
    [InlineData("page")]
    public async Task UnknownSchemaIsALimitationAndNeverComplete(string kind)
    {
        using var fixture = new Fixture(); fixture.CopyProject();
        var file = Path.Combine(fixture.Root, kind == "project" ? "Investigation/UnitMetrics.pbip" : "Investigation/UnitMetrics.Report/definition/pages/units/page.json");
        var text = await File.ReadAllTextAsync(file);
        await File.WriteAllTextAsync(file, kind == "project" ? text.Replace("\"1.0\"", "\"999.0\"") : text.Replace("page/2.0.0", "page/99.0.0"));
        var result = await new PowerBiPbipProvider().InspectAsync(fixture.Input("Investigation/UnitMetrics.pbip", ReportFormat.PBIP), default);
        Assert.Contains(result.Limitations, x => x.StartsWith("Unsupported")); Assert.DoesNotContain("Page", result.CompleteKinds);
    }

    [Theory]
    [InlineData("2008/01")]
    [InlineData("2010/01")]
    [InlineData("2016/01")]
    public async Task RdlExtractsQueriesParametersFieldsGroupsAndAllLeafExpressions(string schema)
    {
        using var f = new Fixture();
        var original = await File.ReadAllTextAsync(Path.Combine(Samples, "RDL/DepartmentTotals.rdl"));
        await File.WriteAllTextAsync(Path.Combine(f.Root, "report.rdl"), original.Replace("2016/01", schema));
        var result = await new SsrsRdlProvider().InspectAsync(f.Input("report.rdl", ReportFormat.RDL), default);
        Assert.Contains(result.Components, x => x.Kind == "Dataset" && x.Name == "DepartmentSales");
        Assert.Contains(result.Components, x => x.Kind == "Query" && x.Definition.Contains("@Departments"));
        Assert.Contains(result.Components, x => x.Kind == "QueryParameter" && x.Name == "@Departments");
        Assert.Contains(result.Components, x => x.Kind == "Expression" && x.Definition == "=Parameters!Departments.Value");
        Assert.Contains(result.Components, x => x.Kind == "Expression" && x.Definition.Contains("Sum(Fields!Amount.Value"));
        Assert.Contains(result.Components, x => x.Kind == "TablixGroup" && x.Name == "DepartmentGroup");
        Assert.Contains(result.Dependencies, x => x.Reference == "Fields!Amount" && x.Verified);
    }

    [Fact]
    public async Task RdlResolvesLocalSharedFilesAndStopsCircularSubreports()
    {
        using var f = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(f.Root, "report.rdl"), Rdl("""
            <DataSets><DataSet Name="Shared"><SharedDataSet><SharedDataSetReference>shared</SharedDataSetReference></SharedDataSet></DataSet></DataSets>
            <Subreport Name="Self"><ReportName>report</ReportName></Subreport>
            """));
        await File.WriteAllTextAsync(Path.Combine(f.Root, "shared.rsd"), """<SharedDataSet xmlns="http://schemas.microsoft.com/sqlserver/reporting/2010/01/shareddatasetdefinition"><DataSet Name="SharedData"><Query><CommandText>select 1</CommandText></Query></DataSet></SharedDataSet>""");
        var result = await new SsrsRdlProvider().InspectAsync(f.Input("report.rdl", ReportFormat.RDL), default);
        Assert.Contains(result.Components, x => x.Kind == "Dataset" && x.Name == "SharedData");
        Assert.Contains(result.Limitations, x => x.Contains("Circular"));
        Assert.Contains(result.Dependencies, x => x.Relationship == "Inspected local dependency");
    }

    [Fact]
    public async Task RdlFindsMissingFieldsParametersScopesAndPotentialPageWidth()
    {
        using var f = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(f.Root, "report.rdl"), Rdl("""
            <Width>9in</Width><Textbox Name="Subtotal"><Value>=Sum(Fields!Missing.Value, "UnknownScope") + Parameters!Absent.Value</Value></Textbox>
            <Page><PageWidth>8in</PageWidth><LeftMargin>1in</LeftMargin><RightMargin>1in</RightMargin></Page>
            """));
        var result = await new SsrsRdlProvider().InspectAsync(f.Input("report.rdl", ReportFormat.RDL), default);
        Assert.Contains(result.Findings, x => x.Description.Contains("field reference"));
        Assert.Contains(result.Findings, x => x.Description.Contains("parameter reference"));
        Assert.Contains(result.Findings, x => x.Description.Contains("aggregate scope"));
        Assert.Contains(result.Findings, x => x.Description.Contains("page width"));
        Assert.All(result.Findings, x => Assert.Equal("Static", x.ValidationType));
    }

    [Fact]
    public async Task RdlDoesNotRetainConnectionCredentialsOrExecuteCustomCode()
    {
        using var f = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(f.Root, "report.rdl"), Rdl("""
            <DataSources><DataSource Name="Private"><ConnectionProperties><DataProvider>SQL</DataProvider><ConnectString>Server=secret-server;Password=secret-password</ConnectString></ConnectionProperties></DataSource></DataSources>
            <Code>Throw New Exception("must never run")</Code><Textbox Name="Value"><Value>=Code.Calculate()</Value></Textbox>
            """));
        var result = await new SsrsRdlProvider().InspectAsync(f.Input("report.rdl", ReportFormat.RDL), default);
        Assert.DoesNotContain("secret-password", JsonSerializer.Serialize(result)); Assert.DoesNotContain("secret-server", JsonSerializer.Serialize(result));
        Assert.Contains(result.Components, x => x.Kind == "Expression" && x.Definition == "=Code.Calculate()");
    }

    [Theory]
    [InlineData("../outside.rdl")]
    [InlineData("nested/../../outside.rdl")]
    [InlineData("C:\\private.rdl")]
    [InlineData("\\\\server\\share\\private.rdl")]
    public void SourceRejectsTraversalAndArbitraryAbsolutePaths(string path)
    {
        using var f = new Fixture(); Assert.Throws<UnauthorizedAccessException>(() => f.Input(path, ReportFormat.RDL));
    }

    [Fact]
    public async Task RejectsMaliciousXmlAndOversizedDefinitions()
    {
        using var f = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(f.Root, "report.rdl"), "<!DOCTYPE Report [<!ENTITY x SYSTEM 'file:///private'>]>" + Rdl("<Textbox Name='x'><Value>&x;</Value></Textbox>"));
        await Assert.ThrowsAsync<XmlException>(() => new SsrsRdlProvider().InspectAsync(f.Input("report.rdl", ReportFormat.RDL), default));
        await File.WriteAllTextAsync(Path.Combine(f.Root, "big.json"), new string(' ', ReportFiles.MaximumDefinitionBytes + 1));
        Assert.Throws<InvalidDataException>(() => f.Input("big.json", ReportFormat.PBIP).Read(Path.Combine(f.Root, "big.json")));
        await File.WriteAllTextAsync(Path.Combine(f.Root, "report.rdl"), Rdl(string.Concat(Enumerable.Repeat("<X>", 70)) + string.Concat(Enumerable.Repeat("</X>", 70))));
        await Assert.ThrowsAsync<InvalidDataException>(() => new SsrsRdlProvider().InspectAsync(f.Input("report.rdl", ReportFormat.RDL), default));
    }

    [Fact]
    public void RejectsSymbolicLinkEscapes()
    {
        using var f = new Fixture();
        var link = Path.Combine(f.Root, "escape");
        try { Directory.CreateSymbolicLink(link, Path.GetTempPath()); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return; } // Windows CI may lack symbolic-link privilege.
        Assert.Throws<UnauthorizedAccessException>(() => f.Input("escape/report.rdl", ReportFormat.RDL));
        Directory.Delete(link);
    }

    [Fact]
    public async Task PbixRequiresExplicitDesktopSelectionAndDoesNotInventBinaryEvidence()
    {
        using var f = new Fixture(); await File.WriteAllBytesAsync(Path.Combine(f.Root, "report.pbix"), [1, 2, 3]);
        var desktop = new PowerBiDesktopProvider(new FakeDesktop());
        Assert.Throws<InvalidDataException>(() => desktop.Select("report.pbix", null));
        Assert.Equal("two", desktop.Select("report.pbix", "two").Id);
        var provider = new PowerBiPbixProvider(new(), desktop);
        var result = await provider.InspectAsync(f.Input("report.pbix", ReportFormat.PBIX), default);
        Assert.Empty(result.Components); Assert.False(result.LiveModel); Assert.False(result.ReportDefinition);
        Assert.Contains(result.Capabilities, x => x.Operation == InspectionOperation.QueryExecution && !x.Supported);
        Assert.Contains(result.Limitations, x => x.Contains("report-level calculations"));
    }

    [Fact]
    public async Task PbixImportContainsActualReportAndSeparateModelMeasures()
    {
        using var f = new Fixture(); f.CopyProject(); await File.WriteAllBytesAsync(Path.Combine(f.Root, "report.pbix"), [1, 2, 3]);
        var provider = new PowerBiPbixProvider(new(), new(new FakeDesktop()));
        var input = new ReportInput(new("fixture", f.Root), "report.pbix", ReportFormat.PBIX) { DefinitionImport = "Investigation/UnitMetrics.pbip" };
        var result = await provider.InspectAsync(input, default);
        Assert.True(result.ReportDefinition); Assert.False(result.LiveModel);
        Assert.Contains(result.Components, x => x.Kind == "ReportMeasure"); Assert.Contains(result.Components, x => x.Kind == "Measure");
    }

    [Fact]
    public async Task PowerBiServiceUsesOnlyApprovedGetRoutesAndDoesNotReadUnapprovedModels()
    {
        var workspace = Guid.NewGuid().ToString(); var report = Guid.NewGuid().ToString(); var model = Guid.NewGuid().ToString();
        var handler = new FakeHttp(request => request.RequestUri!.AbsolutePath.EndsWith("/pages", StringComparison.Ordinal)
            ? "{\"value\":[{\"name\":\"units\",\"displayName\":\"Unit Metrics\"}]}"
            : JsonSerializer.Serialize(new { id = report, name = "Test", datasetId = model }));
        var env = new ReportingEnvironment("test", SourceKind.PowerBiWorkspace, "https://api.powerbi.com/v1.0/myorg", [workspace], true);
        var provider = new PowerBiServiceProvider(env, new(new(handler), env));
        var result = await provider.InspectAsync(workspace, report, ReportFormat.PBIX, default);
        Assert.All(handler.Requests, x => Assert.Equal(HttpMethod.Get, x.Method));
        Assert.DoesNotContain(handler.Requests, x => x.Uri.Contains("datasets/"));
        Assert.False(result.ReportDefinition); Assert.Contains(result.Components, x => x.Kind == "Page");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => provider.DiscoverAsync(Guid.NewGuid().ToString(), default));
    }

    [Fact]
    public async Task ReportServerReadsRdlDefinitionWithoutExecution()
    {
        var report = Guid.NewGuid().ToString();
        var handler = new FakeHttp(request => request.RequestUri!.AbsolutePath.EndsWith("/$value", StringComparison.Ordinal)
            ? Rdl("<ReportParameters><ReportParameter Name='Period'><DataType>Integer</DataType></ReportParameter></ReportParameters>")
            : "{\"Name\":\"Test\",\"Path\":\"/Approved/Test\"}");
        var env = new ReportingEnvironment("test", SourceKind.SsrsServer, "https://reports.example.test/reports/api/v2.0", ["/Approved"], true);
        var result = await new SsrsReportServerProvider(env, new(new(handler), env)).InspectAsync("/Approved", report, ReportFormat.RDL, default);
        Assert.Contains(result.Components, x => x.Kind == "Parameter" && x.Name == "Period");
        Assert.All(handler.Requests, x => Assert.Equal(HttpMethod.Get, x.Method));
        Assert.DoesNotContain(handler.Requests, x => x.Uri.Contains("Execution") || x.Uri.Contains("Render"));
    }

    private static string Rdl(string body) => "<Report xmlns='http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition'>" + body + "</Report>";
    private sealed class FakeDesktop : IDesktopModelReader
    {
        public IReadOnlyList<DesktopModelConnection> Discover(string reportId) => [new("one", "First", 1001, Guid.NewGuid().ToString(), reportId), new("two", "Second", 1002, Guid.NewGuid().ToString(), reportId)];
        public Task<string> ReadModelAsync(DesktopModelConnection connection, CancellationToken token) => Task.FromResult("{\"name\":\"Model\"}");
    }
    private sealed class FakeHttp(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Uri)> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { Requests.Add((request.Method, request.RequestUri!.AbsoluteUri)); return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(request), Encoding.UTF8) }); }
    }
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "ReportIntelligence-test-" + Guid.NewGuid().ToString("N"));
        public Fixture() => Directory.CreateDirectory(Root);
        public ReportInput Input(string path, ReportFormat format) => new(new("fixture", Root), path, format);
        public void CopyProject()
        {
            foreach (var file in Directory.GetFiles(Path.Combine(Samples, "Investigation"), "*", SearchOption.AllDirectories))
            { var target = Path.Combine(Root, Path.GetRelativePath(Samples, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); }
        }
        public void Dispose() => Directory.Delete(Root, true);
    }
}
