using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Application;
using ReportIntelligence.Core;
using ReportIntelligence.Data;

namespace ReportIntelligence.Web;

public sealed record SourcesModel(IReadOnlyList<ReportSource> Sources, string[] ApprovedRoots);
public sealed record ExplorerModel(InspectionOverview Overview, Page<ReportComponent> Components, Page<SnapshotInfo> Versions,
    Page<InspectionFinding> Findings, string? Kind, string? Search);

[Authorize(Policy = WorkspaceAuth.BrowserRead)]
public sealed class ReportingController(ReportingEngine engine, ReportingConfiguration configuration, ILogger<ReportingController> log) : Controller
{
    [HttpGet("/report-explorer")]
    public async Task<IActionResult> Index(string? query, int offset, CancellationToken token) => View(await engine.SearchAsync(query, offset, 10, token));

    [HttpGet("/report-sources"), Authorize(Policy = WorkspaceAuth.ReportsAdmin)]
    public async Task<IActionResult> Sources(CancellationToken token) => View(new SourcesModel(await engine.Sources.AsNoTracking().ToListAsync(token), configuration.Roots.Select(x => x.Id).Concat((configuration.Environments ?? []).Where(x => x.Approved).Select(x => x.Id)).ToArray()));

    [HttpPost("/report-sources"), Authorize(Policy = WorkspaceAuth.ReportsAdmin), ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(string name, SourceKind kind, string rootId, string location, string environment,
        string? businessArea, string? developer, bool recursive, string? conversations, CancellationToken token)
    {
        if (!ModelState.IsValid) return BadRequest();
        try
        {
            await engine.RegisterSourceAsync(name, kind, rootId, location, environment, businessArea ?? "", developer ?? "", recursive,
                Split(conversations), token);
            Audit("source.registered"); return RedirectToAction(nameof(Sources));
        }
        catch (Exception e) when (e is InvalidDataException or UnauthorizedAccessException or IOException or ArgumentException)
        { return BadRequest("Source registration failed. Use an operator-approved root and an existing source-relative location on the server."); }
    }

    [HttpPost("/report-sources/{id:guid}/discover"), Authorize(Policy = WorkspaceAuth.ReportsAdmin), ValidateAntiForgeryToken]
    public async Task<IActionResult> Discover(Guid id, CancellationToken token)
    {
        try { await engine.DiscoverAsync(id, token); Audit("source.discovered"); return RedirectToAction(nameof(Index)); }
        catch (Exception e) when (e is InvalidDataException or UnauthorizedAccessException or IOException)
        { return BadRequest("Discovery unavailable. Check approved source permissions and discovery limits."); }
    }

    [HttpPost("/report-sources/{id:guid}/status"), Authorize(Policy = WorkspaceAuth.ReportsAdmin), ValidateAntiForgeryToken]
    public async Task<IActionResult> Status(Guid id, bool enabled, [FromServices] WorkspaceDb db, CancellationToken token)
    {
        var source = await engine.Sources.SingleOrDefaultAsync(x => x.Id == id, token); if (source is null) return NotFound();
        source.Enabled = enabled; await db.SaveChangesAsync(token); Audit("source.status"); return RedirectToAction(nameof(Sources));
    }

    [HttpPost("/report-explorer/{id}/inspect"), Authorize(Policy = WorkspaceAuth.ReportsAdmin), ValidateAntiForgeryToken]
    public async Task<IActionResult> Inspect(string id, string version, string? revision, CancellationToken token)
    {
        try { var snapshot = await engine.InspectAsync(id, version, revision, token); Audit("report.inspected"); return RedirectToAction(nameof(Details), new { id, snapshotId = snapshot }); }
        catch (Exception e) when (e is InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        { return BadRequest("Inspection failed. Check provider capabilities, source permissions, schema versions and size limits. No source was modified."); }
    }

    [HttpPost("/report-explorer/{id}/metadata"), Authorize(Policy = WorkspaceAuth.ReportsAdmin), ValidateAntiForgeryToken]
    public async Task<IActionResult> Metadata(string id, string name, string? description, string? aliases, string? definitionImport, string? desktopConnectionId, CancellationToken token)
    {
        if (!ModelState.IsValid) return BadRequest();
        try { await engine.UpdateReportAsync(id, name, description ?? "", Split(aliases), definitionImport, desktopConnectionId, token); Audit("report.metadata"); return RedirectToAction(nameof(Index)); }
        catch (Exception e) when (e is InvalidDataException or UnauthorizedAccessException) { return BadRequest("Report metadata unavailable or invalid."); }
    }

    [HttpGet("/report-explorer/{id}")]
    public async Task<IActionResult> Details(string id, Guid? snapshotId, string? kind, string? search, int offset, CancellationToken token)
    {
        var overview = await engine.OverviewAsync(id, snapshotId, token); if (overview is null) return NotFound("No authorized inspection snapshot. Inspect the report from Report Explorer first.");
        var sid = overview.Snapshot.Id;
        return View(new ExplorerModel(overview, await engine.ComponentsAsync(id, sid, kind, search, offset, 10, token),
            await engine.VersionsAsync(id, 0, 10, token), await engine.FindingsAsync(id, sid, 0, 10, token), kind, search));
    }

    [HttpGet("/report-explorer/{id}/code")]
    public async Task<IActionResult> Code(string id, Guid snapshotId, string componentId, int offset, CancellationToken token) =>
        await engine.CodeAsync(id, snapshotId, componentId, offset, token) is { } code ? Content(code, "text/plain") : NotFound();

    [HttpGet("/report-explorer/{id}/compare")]
    public async Task<IActionResult> Compare(string id, Guid before, string otherReportId, Guid after, int offset, CancellationToken token) =>
        await engine.CompareAsync(id, before, otherReportId, after, offset, 10, token) is { } comparison ? View(comparison) : NotFound();

    private static string[] Split(string? text) => (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private void Audit(string operation) => log.LogInformation("Reporting administration {Operation} actor {Actor} trace {Trace}", operation, User.FindFirst("oid")?.Value ?? "local", HttpContext.TraceIdentifier);
}
