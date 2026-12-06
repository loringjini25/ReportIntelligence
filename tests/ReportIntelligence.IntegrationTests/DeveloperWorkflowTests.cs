using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using ReportIntelligence.AI;
using ReportIntelligence.Application;
using ReportIntelligence.Core;
using ReportIntelligence.Data;
using ReportIntelligence.Web;
using Xunit;

namespace ReportIntelligence.IntegrationTests;

public sealed partial class TechnicalWorkflowTests
{
    [Fact]
    public async Task PartialApprovalTracksManualImplementationValidationAndRevokedEvidence()
    {
        using var fixture = new TemporaryDirectory();
        var path = Path.Combine(fixture.Path, "UnitTotals.rdl");
        var original = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Samples", "Investigation", "UnitTotals.rdl"));
        await File.WriteAllTextAsync(path, original);
        using var baseHost = new Host(fixture.Path, new AiTeamsFixture("The UnitTotals report has incorrect subtotals by department."));
        var clock = new WorkspaceClock(DateTimeOffset.UtcNow);
        using var host = baseHost.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IAiProvider>();
            services.AddSingleton<IAiProvider, TwoChangeProvider>();
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        }));
        using var browser = host.CreateClient();
        await using var scope = host.Services.CreateAsyncScope();
        var reports = scope.ServiceProvider.GetRequiredService<ReportingEngine>();
        var source = await reports.RegisterSourceAsync("Synthetic review", SourceKind.RdlFile, "technical-tests", "UnitTotals.rdl", "Development",
            "Finance", "Fixture developer", false, [], default);
        var report = Assert.Single(await reports.DiscoverAsync(source.Id, default));
        var initialSnapshot = await reports.InspectAsync(report.Id, "original", null, default);
        scope.ServiceProvider.GetRequiredService<AiOptions>().SourceClassifications[source.Id.ToString("D")] = DataClassification.Synthetic;
        var request = await ImportAiRequest(scope.ServiceProvider, report.Id);
        var ai = scope.ServiceProvider.GetRequiredService<AiInvestigations>();
        var workspace = scope.ServiceProvider.GetRequiredService<DeveloperWorkspace>();
        var run = (await ai.StartAsync(request.Id, AiScope.SsrsExpression, null, "mock", default))!;
        Assert.True(await ai.ProcessNextAsync(default));
        Assert.Equal(AiRunState.PendingReview, (await ai.ResultsAsync(run.Id, default))!.Run.State);

        var changePage = $"/developer/change/{run.Id}/Change-1";
        var html = await browser.GetStringAsync(changePage);
        Assert.Contains("Code comparison", html);
        Assert.Contains("Not executed", html);
        var csrf = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]+value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(csrf);
        var approve = new Dictionary<string, string> { ["target"] = "Change", ["targetId"] = "Change-1", ["action"] = "Approve",
            ["revision"] = "0", ["__RequestVerificationToken"] = csrf };
        using var missingCsrf = await browser.PostAsync($"/developer/review/{run.Id}", new FormUrlEncodedContent(approve.Where(x => x.Key != "__RequestVerificationToken")));
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        using var decision = await browser.PostAsync($"/developer/review/{run.Id}", new FormUrlEncodedContent(approve));
        Assert.Equal(HttpStatusCode.OK, decision.StatusCode);
        Assert.False(await workspace.ReviewAsync(run.Id, new(ReviewTarget.Change, "Change-1", WorkAction.Reject, 0), default));
        Assert.True(await workspace.ReviewAsync(run.Id, new(ReviewTarget.Change, "Change-2", WorkAction.Reject, 0, "Review the approved parameter requirement."), default));
        Assert.Contains("Partially approved", await browser.GetStringAsync($"/developer/review/{run.Id}"));
        var task = Assert.Single((await workspace.TasksAsync(new(Status: WorkStatus.AwaitingImplementation), default)).Items);
        Assert.Equal("Change-1", task.ChangeId);
        Assert.Equal(original, await File.ReadAllTextAsync(path));

        var snapshotText = original.Replace("DepartmentSales\")</Value>", "DepartmentGroup\")</Value>", StringComparison.Ordinal);
        Assert.NotEqual(original, snapshotText);
        await File.WriteAllTextAsync(path, snapshotText);
        var actualSnapshot = await reports.InspectAsync(report.Id, "manually implemented", null, default);
        Assert.NotEqual(initialSnapshot, actualSnapshot);
        Assert.False(await workspace.ReviewAsync(run.Id, new(ReviewTarget.Change, "Change-2", WorkAction.Approve, 1), default));
        Assert.True(await workspace.ImplementAsync(run.Id, "Change-1", 1, new(clock.GetUtcNow(), "supplied actor",
            "Development", "Implemented the approved group aggregation manually.", null, "Synthetic fixture", "sample-commit", "2", null, null, null,
            actualSnapshot, null), default));
        var detail = (await workspace.ChangeAsync(run.Id, "Change-1", default))!;
        Assert.Equal(WorkStatus.AwaitingValidation, detail.Task.Status);
        Assert.Equal("Exact textual match", Assert.Single(detail.Implementations).Match);
        Assert.NotEqual("supplied actor", detail.Implementations[0].Implementation.ImplementedBy);
        var check = Assert.Single(detail.Plan);
        Assert.False(await workspace.ValidateAsync(run.Id, "Change-1", 2, new(check.Id, null, "manual", null, ValidationState.Passed), default));
        Assert.True(await workspace.ValidateAsync(run.Id, "Change-1", 2, new(check.Id, "Observed a mismatch", "Sanitized fixture observations",
            null, ValidationState.Failed), default));
        Assert.Equal(WorkStatus.ValidationFailed, (await workspace.ChangeAsync(run.Id, "Change-1", default))!.Task.Status);
        Assert.True(await workspace.ValidateAsync(run.Id, "Change-1", 3, new(check.Id, "Each group shows its own value.", "Test fixture review",
            null, ValidationState.Passed), default));
        Assert.True(await workspace.ReviewAsync(run.Id, new(ReviewTarget.Change, "Change-1", WorkAction.Close, 4), default));
        Assert.Equal(WorkStatus.Closed, (await workspace.ChangeAsync(run.Id, "Change-1", default))!.Task.Status);
        Assert.Equal(snapshotText, await File.ReadAllTextAsync(path));

        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var summary = await workspace.SummaryAsync(day, day, "UTC", false, default);
        Assert.Equal(1, summary.Counts["New requests"]);
        Assert.Equal(1, summary.Counts["Approved changes"]);
        Assert.Equal(1, summary.Counts["Rejected changes"]);
        Assert.Equal(1, summary.Counts["Closed requests"]);
        Assert.Equal(1, (await workspace.SummaryAsync(day.AddDays(-3), day.AddDays(3), "UTC", true, default)).Counts["New requests"]);

        var export = new ExportSelection("investigation", run.Id, "Change-1");
        var dataset = (await workspace.ExportDataAsync(export, default))!;
        var exportId = (await workspace.SaveExportAsync(export, "json", dataset.Digest,
            DeveloperDocuments.Render(dataset, "json", "Fixture reviewer", clock.GetUtcNow()), 60, default))!.Value;
        using var document = JsonDocument.Parse((await workspace.DownloadAsync(exportId, default))!.Bytes);
        Assert.Contains("DepartmentGroup", document.RootElement.GetRawText());

        var scheduleTime = TimeOnly.FromDateTime(clock.GetUtcNow().UtcDateTime.AddMinutes(2));
        Assert.True(await workspace.ScheduleAsync(false, true, "UTC", scheduleTime, default));
        var next = Assert.Single(await workspace.SchedulesAsync(default)).Next!.Value;
        clock.Now = next.AddSeconds(1);
        Assert.True(await workspace.ProcessSummaryAsync(scope.ServiceProvider.GetRequiredService<AiWorkerIdentity>(), default));
        Assert.False(await workspace.ProcessSummaryAsync(scope.ServiceProvider.GetRequiredService<AiWorkerIdentity>(), default));
        Assert.Single(await workspace.SummaryHistoryAsync(default));

        using var machine = host.CreateClient();
        machine.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new() { Endpoint = new Uri(machine.BaseAddress!, "mcp"),
            TransportMode = HttpTransportMode.StreamableHttp }, machine));
        var args = new Dictionary<string, object?> { ["runId"] = run.Id, ["changeId"] = "Change-1" };
        var result = await mcp.CallToolAsync("get_validation_results", args);
        Assert.Contains("Passed", result.StructuredContent!.Value.GetRawText());

        var db = scope.ServiceProvider.GetRequiredService<WorkspaceDb>();
        var grant = await db.ReportSourceGrants.SingleAsync(x => x.SourceId == source.Id);
        db.ReportSourceGrants.Remove(grant);
        await db.SaveChangesAsync();
        Assert.Empty(await workspace.SummaryHistoryAsync(default));
        Assert.Null(await workspace.DownloadAsync(exportId, default));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(changePage)).StatusCode);
        Assert.True((await mcp.CallToolAsync("get_validation_results", args)).IsError);
    }

    [Fact]
    public async Task BusinessRulesKeepDatedVersionsAndFeedbackReturnsAsLocalContext()
    {
        using var host = new Host(graph: new AiTeamsFixture("UnitTotals displays incorrect subtotals for departments."));
        using var browser = host.CreateClient();
        await using var scope = host.Services.CreateAsyncScope();
        var reports = scope.ServiceProvider.GetRequiredService<ReportingEngine>();
        var source = await reports.RegisterSourceAsync("Business rule fixture", SourceKind.RdlFile, "synthetic", "Investigation/UnitTotals.rdl",
            "Development", "", "", false, [], default);
        var report = Assert.Single(await reports.DiscoverAsync(source.Id, default));
        await reports.InspectAsync(report.Id, "fixture", null, default);
        var request = await ImportAiRequest(scope.ServiceProvider, report.Id);
        var ai = scope.ServiceProvider.GetRequiredService<AiInvestigations>();
        var workspace = scope.ServiceProvider.GetRequiredService<DeveloperWorkspace>();
        var prior = new BusinessRuleDraft(null, 0, report.Id, null, null, "Department policy", "Former grouping",
            "Use policy One.", new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31), true, "Fixture policy", DataClassification.Synthetic);
        Assert.True(await ai.SaveRuleAsync(prior, default));
        var v1 = Assert.Single((await ai.RulesAsync(report.Id, null, 0, default)).Items);
        Assert.False(await ai.SaveRuleAsync(prior with { Series = v1.Series, PreviousVersion = 1, Starts = new(2025, 12, 20),
            Ends = null }, default));
        Assert.True(await ai.SaveRuleAsync(prior with { Series = v1.Series, PreviousVersion = 1, Starts = new(2026, 1, 1), Ends = null,
            Calculation = "Use policy Two." }, default));
        var history = (await workspace.RuleHistoryAsync(v1.Series, 0, default)).Items;
        Assert.Equal(2, history.Count);
        Assert.Contains("Effective period changed", (await workspace.CompareRulesAsync(v1.Id, history[0].Id, default))!.Differences);

        var historic = (await ai.StartAsync(request.Id, AiScope.SsrsExpression, null, "mock", default, new(2025, 4, 4)))!;
        Assert.True(await ai.ProcessNextAsync(default));
        Assert.Contains((await Evidence(ai, historic.Id)), x => x.Kind == EvidenceKind.BusinessRule && x.Content.Contains("policy One.", StringComparison.Ordinal));
        Assert.True(await workspace.SaveFeedbackAsync(historic.Id, new(FeedbackKind.BusinessInterpretation, "Review the affected period.",
            "The department date is the relevant period.", null, null, ["E1"], true), default));

        var current = (await ai.StartAsync(request.Id, AiScope.SsrsExpression, null, "mock", default, new(2026, 4, 4)))!;
        Assert.True(await ai.ProcessNextAsync(default));
        var evidence = await Evidence(ai, current.Id);
        Assert.Contains(evidence, x => x.Kind == EvidenceKind.BusinessRule && x.Content.Contains("policy Two.", StringComparison.Ordinal));
        Assert.Contains(evidence, x => x.Kind == EvidenceKind.ReviewerFeedback && x.Content.Contains("relevant period", StringComparison.Ordinal));
        Assert.Equal(2, (await workspace.RuleHistoryAsync(v1.Series, 0, default)).Items.Count);

        Assert.True(await workspace.ImportAsync(new("Source policy", report.Id, null, 0, history[0].Id, current.Id, "txt",
            "Policy fixture, password=fixture-hidden-value.", new string('A', 64), false), default));
        var doc = Assert.Single((await workspace.KnowledgeAsync(report.Id, "Policy", 0, default)).Items);
        var excerpt = (await workspace.KnowledgeEvidenceAsync(doc.Id, 0, default))!;
        Assert.DoesNotContain("fixture-hidden-value", excerpt.Text);
    }

    [Theory]
    [InlineData("txt")]
    [InlineData("md")]
    [InlineData("json")]
    [InlineData("docx")]
    [InlineData("xlsx")]
    [InlineData("pdf")]
    public async Task ExportFormatsPreserveCodeAndTreatFormulaTextAsText(string format)
    {
        var report = new ExportDataset("Synthetic report", new { Definition = "=SUM(Amount)" }, ["=SUM(Amount)", "Department ref"],
            new Dictionary<string, string[][]> { ["Overview"] = [["Definition"], ["=SUM(Amount)"]] }, "digest");
        var bytes = DeveloperDocuments.Render(report, format, "Fixture reviewer", DateTimeOffset.UtcNow);
        Assert.NotEmpty(bytes);
        if (format == "json")
        {
            using var json = JsonDocument.Parse(bytes);
            Assert.Contains("=SUM(Amount)", json.RootElement.GetRawText());
        }
        else if (format == "xlsx")
        {
            using var workbook = SpreadsheetDocument.Open(new MemoryStream(bytes), false);
            var cells = workbook.WorkbookPart!.WorksheetParts.SelectMany(x => x.Worksheet!.Descendants<Cell>()).ToArray();
            Assert.DoesNotContain(cells, x => x.CellFormula is not null);
            Assert.Contains(cells, x => x.DataType?.Value == CellValues.InlineString && x.InnerText == "=SUM(Amount)");
        }
        else
        {
            using var stream = new MemoryStream(bytes);
            var upload = new FormFile(stream, 0, bytes.Length, "file", "fixture." + format);
            Assert.Contains("SUM(Amount)", (await DeveloperDocuments.ExtractAsync(upload, default)).Text);
        }
    }

    [Fact]
    public async Task RejectsActiveOfficePartsAndExternalXmlEntities()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("word/vbaProject.bin").Open());
            await writer.WriteAsync("synthetic content");
        }
        buffer.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => DeveloperDocuments.ExtractAsync(new FormFile(buffer, 0, buffer.Length,
            "file", "active.docx"), default));
        var source = Encoding.UTF8.GetBytes("""<!DOCTYPE a [<!ENTITY read SYSTEM "file:///test-fixture">]><a>&read;</a>""");
        await Assert.ThrowsAsync<InvalidDataException>(() => DeveloperDocuments.ExtractAsync(new FormFile(new MemoryStream(source),
            0, source.Length, "file", "active.xml"), default));
    }

    private static async Task<AiEvidence[]> Evidence(AiInvestigations ai, Guid run)
    {
        var list = new List<AiEvidence>();
        int? offset = 0;
        while (offset is { } pageNumber)
        {
            var page = await ai.EvidenceAsync(run, pageNumber, default);
            list.AddRange(page.Items);
            offset = page.NextOffset;
        }
        return list.ToArray();
    }

    private sealed class WorkspaceClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TwoChangeProvider : IAiProvider
    {
        public bool Supports(AiProviderKind kind) => kind == AiProviderKind.Mock;
        public AiProviderStatus Describe(AiProfile p, bool enabled) => new LocalAiProviders().Describe(p, enabled);
        public Task<bool?> ProbeAsync(AiProfile p, CancellationToken token) => Task.FromResult<bool?>(null);
        public Task<AiProviderResponse> ExecuteAsync(AiProfile profile, AiInvocation request, CancellationToken token)
        {
            var subtotal = request.Evidence.Single(x => x.Name == "DepartmentSubtotal: Value");
            var parameter = request.Evidence.First(x => x.Name == "@Departments: Value");
            var source = request.Evidence.First(x => x.Kind == EvidenceKind.Request);
            var findings = new TechnicalFinding[] { new("F1", "The department subtotal uses dataset scope.", FindingStatus.SupportedStaticFinding,
                [subtotal.Id], .9m), new("F2", "The query parameter is bound to the department selection.", FindingStatus.ConfirmedSourceObservation,
                [parameter.Id], .8m) };
            var validation = new[] { new ValidationScenario("Compare department totals.", "Each group shows its own value.", [subtotal.Id]) };
            var response = new ModelRecommendation("Two fixture proposals for review", findings, [],
                [new(subtotal.Id, "F1", source.Id, subtotal.Content.Replace("DepartmentSales", "DepartmentGroup", StringComparison.Ordinal),
                    "Use group scope", [], [validation[0].Description], 1),
                 new(parameter.Id, "F2", source.Id, "=Parameters!Departments.Label", "Consider an alternate parameter binding.", [],
                    ["Check the configured parameter values."], 2)], [], validation, [], []);
            return Task.FromResult(new AiProviderResponse(JsonSerializer.Serialize(response, RecommendationContract.Json), null, null));
        }
    }
}
