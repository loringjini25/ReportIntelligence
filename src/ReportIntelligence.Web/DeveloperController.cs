using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReportIntelligence.Application;
using ReportIntelligence.Core;
using ReportIntelligence.Data;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.Web;

public sealed record DeveloperPage(DeveloperOverview Overview, DeveloperFilter Filter, string? Zone);
public sealed record DeveloperChangePage(ChangeDetail Detail, bool CanReview, bool CanExecuteSql, IReadOnlyList<RegressionDefinition> Regression);
public sealed record DeveloperReviewPage(AiRunResults Result, IReadOnlyList<ReviewEntry> History, IReadOnlyList<FeedbackEntry> Feedback, bool CanReview);
public sealed record DeveloperSummaryPage(DeveloperSummary Summary, bool Weekly, IReadOnlyList<SummaryScheduleInfo> Schedules,
    IReadOnlyList<SummaryHistoryItem> History);
public sealed record DeveloperKnowledgePage(Page<KnowledgeDocumentInfo> Documents, KnowledgeEvidence? Selected, string? Report, string? Search, bool Admin);
public sealed record DeveloperExportsPage(Guid? Run, string? Change, Guid? Series, Guid? Ready);

[Authorize(Policy = WorkspaceAuth.BrowserRead)]
public sealed class DeveloperController(DeveloperWorkspace workspace, IAiInvestigationRead investigations, IAuthorizationService authorization,
    ILogger<DeveloperController> log, IConfiguration configuration, TimeProvider clock) : Controller
{
    [HttpGet("/developer")]
    public async Task<IActionResult> Index(DeveloperFilter filter, string? zone, CancellationToken token)
    {
        if (!ModelState.IsValid || filter.From > filter.To) return BadRequest("Check the filters and dates.");
        try { return View(new DeveloperPage(await workspace.OverviewAsync(filter, zone, token), filter, zone)); }
        catch (ArgumentException ex) { return BadRequest(ex.Message); }
    }

    [HttpGet("/developer/change/{run:guid}/{change}")]
    public async Task<IActionResult> Change(Guid run, string change, CancellationToken token)
    {
        var item = await workspace.ChangeAsync(run, change, token);
        if (item is null) return NotFound();
        return View(new DeveloperChangePage(item, await Can(WorkspaceAuth.BrowserReview), await Can(WorkspaceAuth.ReportsAdmin),
            (await workspace.RegressionAsync(item.Task.ReportId, 0, token)).Items));
    }

    [HttpGet("/developer/review/{run:guid}")]
    public async Task<IActionResult> Review(Guid run, int offset, CancellationToken token)
    {
        if (await investigations.ResultsAsync(run, token) is not { Recommendation: not null } result) return NotFound();
        return View(new DeveloperReviewPage(result, (await workspace.ReviewHistoryAsync(run, offset, token)).Items,
            (await workspace.FeedbackAsync(run, 0, token)).Items, await Can(WorkspaceAuth.BrowserReview)));
    }

    [HttpPost("/developer/review/{run:guid}"), ValidateAntiForgeryToken, Authorize(Policy = WorkspaceAuth.BrowserReview)]
    public async Task<IActionResult> Decision(Guid run, ReviewInput input, CancellationToken token)
    {
        if (!ModelState.IsValid || !Request.Form.ContainsKey("revision") || !await workspace.ReviewAsync(run, input, token))
            return Conflict("The item changed, the transition is unavailable, or source evidence requires a new investigation.");
        return input.Target == ReviewTarget.Change ? RedirectToAction(nameof(Change), new { run, change = input.TargetId }) :
            RedirectToAction(nameof(Review), new { run });
    }

    [HttpPost("/developer/change/{run:guid}/{change}/implementation"), ValidateAntiForgeryToken, Authorize(Policy = WorkspaceAuth.BrowserReview)]
    public async Task<IActionResult> Implement(Guid run, string change, int revision, DateTimeOffset implementedAt, string environment,
        string description, string? actualCode, string? sourceReference, string? sourceRevision, string? reportVersion, string? objectVersion,
        string? notes, string? deviations, Guid? snapshot, CancellationToken token)
    {
        var input = new ManualImplementation(implementedAt, "", environment, description, actualCode, sourceReference, sourceRevision,
            reportVersion, objectVersion, notes, deviations, snapshot, null);
        return Outcome(ModelState.IsValid && Request.Form.ContainsKey("revision") && await workspace.ImplementAsync(run, change, revision, input, token), run, change);
    }

    [HttpPost("/developer/change/{run:guid}/{change}/check"), ValidateAntiForgeryToken, Authorize(Policy = WorkspaceAuth.BrowserReview)]
    public async Task<IActionResult> Check(Guid run, string change, int revision, string description, string expected, ValueKind method,
        decimal tolerance, string? preconditions, string? parameters, string? filters, string? slicers, string? dataset,
        string? environment, string? reportVersion, CancellationToken token)
    {
        var input = new ValidationCheck("", description, expected, preconditions, parameters, filters, slicers, dataset, method, tolerance, environment, reportVersion, []);
        return Outcome(ModelState.IsValid && Request.Form.ContainsKey("revision") && await workspace.SaveCheckAsync(run, change, revision, input, token), run, change);
    }

    [HttpPost("/developer/change/{run:guid}/{change}/validation"), ValidateAntiForgeryToken, Authorize(Policy = WorkspaceAuth.BrowserReview)]
    [RequestSizeLimit(300000)]
    public async Task<IActionResult> Validation(Guid run, string change, int revision, ValidationInput input, IFormFile? expectedFile, IFormFile? actualFile,
        CancellationToken token)
    {
        if (!ModelState.IsValid || !Request.Form.ContainsKey("revision")) return BadRequest();
        try
        {
            if (expectedFile is not null) input = input with { ExpectedTable = await JsonResults(expectedFile, token) };
            if (actualFile is not null) input = input with { ActualTable = await JsonResults(actualFile, token) };
            return Outcome(await workspace.ValidateAsync(run, change, revision, input, token), run, change);
        }
        catch (InvalidDataException ex) { return BadRequest(ex.Message); }
    }

    private static async Task<string> JsonResults(IFormFile file, CancellationToken token)
    {
        if (!file.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || file.Length > 48_000)
            throw new InvalidDataException("Select a JSON result file up to 48 KB.");
        var parsed = await DeveloperDocuments.ExtractAsync(file, token);
        return parsed.Text;
    }

    [HttpPost("/developer/change/{run:guid}/{change}/sql-validation"), ValidateAntiForgeryToken,
     Authorize(Policy = WorkspaceAuth.BrowserReview), Authorize(Policy = WorkspaceAuth.ReportsAdmin)]
    public async Task<IActionResult> SqlValidation(Guid run, string change, int revision, string check, Guid source, string operation, DateOnly? from, DateOnly? to,
        [FromServices] IApprovedValidationProvider validation, CancellationToken token)
    {
        try
        {
            return Outcome(ModelState.IsValid && Request.Form.ContainsKey("revision") &&
                await workspace.ValidateSqlAsync(run, change, revision, check, source, operation, from, to, validation, token), run, change);
        }
        catch (Exception ex) when (ex is InvalidDataException or UnauthorizedAccessException or Microsoft.Data.SqlClient.SqlException or OperationCanceledException)
        {
            return Conflict("The approved validation operation could not be completed.");
        }
    }

    [HttpPost("/developer/review/{run:guid}/feedback"), ValidateAntiForgeryToken, Authorize(Policy = WorkspaceAuth.BrowserReview)]
    public async Task<IActionResult> Feedback(Guid run, FeedbackKind kind, string explanation, string? corrected, string? alternative,
        Guid? rule, string? references, bool approvedForReuse, CancellationToken token)
    {
        var input = new FeedbackNote(kind, explanation, corrected, alternative, rule,
            references?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [], approvedForReuse);
        return ModelState.IsValid && await workspace.SaveFeedbackAsync(run, input, token) ?
            RedirectToAction(nameof(Review), new { run }) : Conflict("Check the feedback and its evidence references.");
    }

    [HttpPost("/developer/regression"), ValidateAntiForgeryToken, Authorize(Policy = WorkspaceAuth.BrowserReview)]
    public async Task<IActionResult> Regression(string report, string? component, string description, string expected, ValueKind method,
        decimal tolerance, Guid? run, string? change, CancellationToken token)
    {
        var check = new ValidationCheck("", description, expected, null, null, null, null, null, method, tolerance, null, null, []);
        return ModelState.IsValid && await workspace.RegisterRegressionAsync(report, component, check, token) ?
            run.HasValue ? RedirectToAction(nameof(Change), new { run, change }) : RedirectToAction(nameof(Index)) :
            Conflict("Check report and component access and the scenario fields.");
    }

    [HttpPost("/developer/change/{run:guid}/{change}/copy-check"), ValidateAntiForgeryToken, Authorize(Policy = WorkspaceAuth.BrowserReview)]
    public async Task<IActionResult> CopyCheck(Guid run, string change, int revision, Guid? definition, Guid? predecessor,
        string? predecessorChange, string? check, CancellationToken token) =>
        Outcome(ModelState.IsValid && Request.Form.ContainsKey("revision") &&
            await workspace.CopyCheckAsync(run, change, revision, definition, predecessor, predecessorChange, check, token), run, change);

    [HttpGet("/developer/summaries")]
    public async Task<IActionResult> Summary(DateOnly? from, DateOnly? to, string? zone, bool weekly, CancellationToken token)
    {
        if (!ModelState.IsValid) return BadRequest("Check dates and time zone.");
        try
        {
            return View(new DeveloperSummaryPage(await workspace.SummaryAsync(from, to, zone, weekly, token), weekly,
                await workspace.SchedulesAsync(token), await workspace.SummaryHistoryAsync(token)));
        }
        catch (ArgumentException ex) { return BadRequest(ex.Message); }
    }

    [HttpPost("/developer/schedules"), ValidateAntiForgeryToken, Authorize(Policy = WorkspaceAuth.BrowserReview)]
    public async Task<IActionResult> Schedule(bool weekly, bool enabled, string zone, TimeOnly time, CancellationToken token)
    {
        if (!ModelState.IsValid) return BadRequest("Check time and time zone.");
        try
        {
            return await workspace.ScheduleAsync(weekly, enabled, zone, time, token) ? RedirectToAction(nameof(Summary), new { weekly }) : Conflict();
        }
        catch (ArgumentException ex) { return BadRequest(ex.Message); }
    }

    [HttpGet("/developer/knowledge")]
    public async Task<IActionResult> Knowledge(string? report, string? search, int offset, Guid? id, int textOffset, CancellationToken token)
    {
        var item = id.HasValue ? await workspace.KnowledgeEvidenceAsync(id.Value, textOffset, token) : null;
        if (id.HasValue && item is null) return NotFound();
        return View(new DeveloperKnowledgePage(await workspace.KnowledgeAsync(report, search, offset, token), item, report, search,
            await Can(WorkspaceAuth.ReportsAdmin)));
    }

    [HttpPost("/developer/knowledge"), ValidateAntiForgeryToken, Authorize(Policy = WorkspaceAuth.ReportsAdmin)]
    [RequestSizeLimit(1_100_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = DeveloperDocuments.MaxUpload)]
    public async Task<IActionResult> Import(string title, string report, Guid? series, int previousVersion, Guid? rule, Guid? run,
        IFormFile file, CancellationToken token)
    {
        if (!ModelState.IsValid || file is null) return BadRequest("Select a file, a title and the report ID.");
        try
        {
            var parsed = await DeveloperDocuments.ExtractAsync(file, token);
            var input = new KnowledgeImport(title, report, series, previousVersion, rule, run, parsed.Format, parsed.Text, parsed.Fingerprint, parsed.Incomplete);
            return await workspace.ImportAsync(input, token) ? RedirectToAction(nameof(Knowledge), new { report }) :
                Conflict("The report, association or document version is unavailable.");
        }
        catch (InvalidDataException ex) { return BadRequest(ex.Message); }
    }

    [HttpGet("/developer/rules/{series:guid}")]
    public async Task<IActionResult> RuleHistory(Guid series, Guid? before, Guid? after, int offset, CancellationToken token)
    {
        var history = await workspace.RuleHistoryAsync(series, offset, token);
        if (history.Items.Count == 0) return NotFound();
        ViewData["Comparison"] = before.HasValue && after.HasValue ? await workspace.CompareRulesAsync(before.Value, after.Value, token) : null;
        ViewData["Series"] = series;
        return View(history);
    }

    [HttpGet("/developer/exports")]
    public IActionResult Exports(Guid? run, string? change, Guid? series, Guid? ready) => View(new DeveloperExportsPage(run, change, series, ready));

    [HttpPost("/developer/exports"), ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateExport(ExportSelection selection, string format, CancellationToken token)
    {
        if (!ModelState.IsValid || DeveloperDocuments.MediaType(format) is null) return BadRequest("Select a supported export.");
        try
        {
            if (await workspace.ExportDataAsync(selection, token) is not { } data) return NotFound();
            var bytes = DeveloperDocuments.Render(data, format, Actor(), clock.GetUtcNow());
            var id = await workspace.SaveExportAsync(selection, format, data.Digest, bytes,
                configuration.GetValue("Developer:ExportRetentionMinutes", 60), token);
            if (id is null) return Conflict("The source changed or the export exceeded its size limit.");
            log.LogInformation("Developer export {Export} created by {Actor}", id, Actor());
            return RedirectToAction(nameof(Exports), new { ready = id });
        }
        catch (ArgumentException ex) { return BadRequest(ex.Message); }
    }

    [HttpGet("/developer/exports/{id:guid}")]
    public async Task<IActionResult> Download(Guid id, CancellationToken token)
    {
        var item = await workspace.DownloadAsync(id, token);
        if (item is null || DeveloperDocuments.MediaType(item.Format) is not { } media) return NotFound();
        log.LogInformation("Developer export {Export} accessed by {Actor}", id, Actor());
        return File(item.Bytes, media, $"report-intelligence-{id:N}.{item.Format}");
    }

    [HttpPost("/developer/exports/{id:guid}/delete"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid id, CancellationToken token)
    {
        if (!await workspace.DeleteExportAsync(id, token)) return NotFound();
        log.LogInformation("Developer export {Export} deleted by {Actor}", id, Actor());
        return RedirectToAction(nameof(Exports));
    }

    private IActionResult Outcome(bool ok, Guid run, string change) => ok ? RedirectToAction(nameof(Change), new { run, change }) :
        Conflict("The proposal or check changed, the action is unavailable, or the submitted evidence is invalid.");
    private string Actor() => User.FindFirstValue("oid") ?? "Local demo";
    private async Task<bool> Can(string policy) => (await authorization.AuthorizeAsync(User, policy)).Succeeded;
}
