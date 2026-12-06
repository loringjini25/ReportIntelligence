using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReportIntelligence.Application;
using ReportIntelligence.Core;
using ReportIntelligence.Data;

namespace ReportIntelligence.Web;

public sealed record DashboardModel(SystemStatus System, Page<RequestSummary> Requests, Page<ReportSummary> Reports, DeveloperOverview Developer);
public sealed record InvestigationModel(Investigation Investigation, ReportSummary? Report, bool CanReview);

[Authorize(Policy = WorkspaceAuth.BrowserRead)]
public sealed class DashboardController(
    ReadWorkspace workspace, WorkspaceMode mode, IReviewWorkflow reviews, IAuthorizationService authorization, DeveloperWorkspace developer) : Controller
{
    [HttpGet("/")]
    public async Task<IActionResult> Index(int offset, CancellationToken cancellationToken) =>
        View(new DashboardModel(workspace.Status, await workspace.RequestsAsync(offset, 10, cancellationToken),
            await workspace.ReportsAsync(0, ReadWorkspace.PageLimit, cancellationToken),
            await developer.OverviewAsync(new(), null, cancellationToken)));

    [HttpGet("/reports/{id}")]
    public async Task<IActionResult> Report(string id, CancellationToken cancellationToken) =>
        await workspace.ReportAsync(id, cancellationToken) is { } report ? View(report) : NotFound();

    [HttpGet("/requests/{id}")]
    public async Task<IActionResult> RequestDetails(string id, CancellationToken cancellationToken)
    {
        var item = await workspace.InvestigationAsync(id, cancellationToken);
        if (item is null) return NotFound();

        var allowed = await authorization.AuthorizeAsync(User, WorkspaceAuth.BrowserReview);
        var report = await workspace.ReportAsync(item.Request.ReportId, cancellationToken);
        return View(new InvestigationModel(item, report?.Report, allowed.Succeeded));
    }

    [HttpPost("/requests/{id}/review")]
    [Authorize(Policy = WorkspaceAuth.BrowserReview)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Review(
        string id, int version, ReviewDecision decision, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || !Request.Form.ContainsKey("version") || !Request.Form.ContainsKey("decision"))
        {
            return BadRequest();
        }

        var actor = mode.Synthetic ? "Local demo reviewer" : User.FindFirstValue("oid") ?? User.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(actor)) return Forbid();

        return await reviews.RecordAsync(id, version, decision, actor, cancellationToken) switch
        {
            ReviewOutcome.Recorded => RedirectToAction(nameof(RequestDetails), new { id }),
            ReviewOutcome.Missing => NotFound(),
            _ => Conflict("This proposal changed or is no longer eligible for review. Reload the investigation.")
        };
    }
}

public static class StatusLabel
{
    public static string For(ReviewStatus status) => status switch
    {
        ReviewStatus.Pending => "Ready for review",
        ReviewStatus.NeedsClarification => "Needs clarification",
        ReviewStatus.RevisionRequested => "Revision requested",
        _ => status.ToString()
    };
}
