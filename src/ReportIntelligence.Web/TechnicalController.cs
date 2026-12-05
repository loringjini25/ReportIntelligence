using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Core;
using ReportIntelligence.Data;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.Web;

public sealed record TechnicalSourcesView(bool Repositories, bool CanManage, Page<TechnicalSourceInfo> Sources,
    IReadOnlyList<(string Id, TechnicalKind Kind)> Profiles);
public sealed record TechnicalObjectsView(Guid SourceId, bool CanManage, Page<TechnicalNode> Objects, Page<TechnicalRun> Runs,
    string? Search, IReadOnlyList<(string Id, ValidationOperation Operation)> Validations);
public sealed record TechnicalDetailView(TechnicalDefinition Definition, Page<TechnicalVersion> Versions, TechnicalGraph Impact);
public sealed record TechnicalGraphView(string Id, Guid? VersionId, bool Reverse, string? Environment,
    string? Kind, Resolution? Resolution, TechnicalGraph Graph);

[Authorize(Policy = WorkspaceAuth.BrowserRead)]
public sealed class TechnicalController(TechnicalEngine technical, IAuthorizationService authorization, ILogger<TechnicalController> logger) : Controller
{
    [HttpGet("/database-connections")]
    [HttpGet("/repository-connections")]
    public async Task<IActionResult> Sources(int offset, CancellationToken token)
    {
        var repositories = Request.Path == "/repository-connections";
        var manage = await CanManage();
        return View(new TechnicalSourcesView(repositories, manage, await technical.SourcesAsync(repositories, offset, token),
            manage ? technical.Profiles(repositories) : []));
    }

    [HttpPost("/technical/register"), Authorize(Policy = WorkspaceAuth.ReportsAdmin), ValidateAntiForgeryToken]
    public Task<IActionResult> Register(string profileId, string name, string environment, string? businessArea,
        string? developer, CancellationToken token) => Manage("register", async () =>
    {
        if (!ModelState.IsValid) return BadRequest("Missing source settings.");
        var id = await technical.RegisterAsync(profileId, name, environment, businessArea, developer, token);
        return RedirectToAction(nameof(Objects), new { id });
    });

    [HttpGet("/technical/{id:guid}")]
    public async Task<IActionResult> Objects(Guid id, string? search, string? schema, int offset, int runOffset, CancellationToken token)
    {
        var manage = await CanManage();
        var objects = await technical.ListObjectsAsync(id, search, schema, offset, manage, token);
        Page<TechnicalRun> runs = new([], null);
        IReadOnlyList<(string Id, ValidationOperation Operation)> validations = [];
        if (manage)
        {
            try { runs = await technical.HistoryAsync(id, runOffset, token); }
            catch (UnauthorizedAccessException) { return NotFound(); }
            try { validations = await technical.ValidationOptionsAsync(id, token); }
            catch (UnauthorizedAccessException) { }
        }
        return View(new TechnicalObjectsView(id, manage, objects, runs, search, validations));
    }

    [HttpPost("/technical/{id:guid}/discover"), Authorize(Policy = WorkspaceAuth.ReportsAdmin), ValidateAntiForgeryToken]
    public Task<IActionResult> Discover(Guid id, bool probe, CancellationToken token) => Manage("discover", async () =>
    {
        await technical.DiscoverAsync(id, probe, token);
        return RedirectToAction(nameof(Objects), new { id });
    });

    [HttpPost("/technical/{id:guid}/status"), Authorize(Policy = WorkspaceAuth.ReportsAdmin), ValidateAntiForgeryToken]
    public Task<IActionResult> Status(Guid id, bool enabled, CancellationToken token) => Manage("status", async () =>
    {
        await technical.SetEnabledAsync(id, enabled, token);
        return RedirectToAction(nameof(Objects), new { id });
    });

    [HttpPost("/technical/{id:guid}/select"), Authorize(Policy = WorkspaceAuth.ReportsAdmin), ValidateAntiForgeryToken]
    public Task<IActionResult> Select(Guid id, string resourceId, bool selected, CancellationToken token) => Manage("select", async () =>
    {
        await technical.SelectAsync(id, resourceId, selected, token);
        return RedirectToAction(nameof(Objects), new { id });
    });

    [HttpPost("/technical/{id:guid}/associate"), Authorize(Policy = WorkspaceAuth.ReportsAdmin), ValidateAntiForgeryToken]
    public Task<IActionResult> Associate(Guid id, string reportId, CancellationToken token) => Manage("associate", async () =>
    {
        if (!ModelState.IsValid) return BadRequest("A registered report ID is required.");
        await technical.AssociateAsync(id, reportId, token);
        return RedirectToAction(nameof(Objects), new { id });
    });

    [HttpPost("/technical/{id:guid}/inspect"), Authorize(Policy = WorkspaceAuth.ReportsAdmin), ValidateAntiForgeryToken]
    public Task<IActionResult> Inspect(Guid id, string resourceId, string? revision, CancellationToken token) => Manage("inspect", async () =>
    {
        var version = await technical.InspectAsync(id, resourceId, revision, token);
        return RedirectToAction(nameof(Detail), new { id = resourceId, version });
    });

    [HttpGet("/technical-evidence/{id}/{version:guid}")]
    public async Task<IActionResult> Detail(string id, Guid version, int offset, int metadataOffset, CancellationToken token)
    {
        var definition = await technical.DefinitionAsync(id, version, offset, metadataOffset, token);
        if (definition is null) return NotFound();
        return View(new TechnicalDetailView(definition, await technical.VersionsAsync(id, 0, token),
            await technical.GraphAsync(id, version, true, null, "Report", null, 0, token)));
    }

    [HttpPost("/technical/{id:guid}/validate"), Authorize(Policy = WorkspaceAuth.ReportsAdmin), ValidateAntiForgeryToken]
    public Task<IActionResult> Validate(Guid id, string operationId, DateOnly? from, DateOnly? to,
        [FromServices] IApprovedValidationProvider validation, CancellationToken token) => Manage("validation", async () =>
    {
        var result = await technical.ValidateAsync(id, operationId, from, to, validation, token);
        return View("Validation", result);
    });

    [HttpGet("/technical-compare")]
    public async Task<IActionResult> Compare(string id, Guid before, string otherId, Guid after, int offset, CancellationToken token) =>
        await technical.CompareAsync(id, before, otherId, after, offset, token) is { } result ? View(result) : NotFound();

    [HttpGet("/dependency-explorer")]
    public async Task<IActionResult> Graph(string? id, Guid? versionId, bool reverse, string? environment, string? kind,
        Resolution? resolution, int offset, CancellationToken token)
    {
        return View(new TechnicalGraphView(id ?? "", versionId, reverse, environment, kind, resolution,
            await technical.GraphAsync(id ?? "", versionId, reverse, environment, kind, resolution, offset, token)));
    }

    private async Task<bool> CanManage() => (await authorization.AuthorizeAsync(User, WorkspaceAuth.ReportsAdmin)).Succeeded;
    private async Task<IActionResult> Manage(string operation, Func<Task<IActionResult>> action)
    {
        if (!ModelState.IsValid) return BadRequest("Invalid resource identifiers.");
        try
        {
            var result = await action();
            logger.LogInformation("Technical administration {Operation} trace {Trace}", operation, HttpContext.TraceIdentifier);
            return result;
        }
        catch (UnauthorizedAccessException) { return NotFound(); }
        catch (DbUpdateException) { return Conflict("The source changed or already exists. Reload and retry."); }
        catch (InvalidDataException e) { return BadRequest(e.Message); }
    }
}
