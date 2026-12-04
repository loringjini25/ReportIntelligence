using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReportIntelligence.Application;
using ReportIntelligence.Core;
using ReportIntelligence.Data;
using ReportIntelligence.Teams;

namespace ReportIntelligence.Web;

public sealed record TeamsMonitorModel(bool Delegated, bool Application, bool Synthetic, bool Administrator,
    IReadOnlyList<TeamsAccount> Accounts, Page<TeamsConversationItem> Conversations, Page<TeamsSyncItem> Runs,
    TeamsDiscovery? Discovery, string? Status);
public sealed record TeamsInboxModel(Page<TeamsRequestItem> Requests, string? Report);
public sealed record TeamsRequestModel(TeamsRequestItem Request, Page<TeamsMessageItem> Messages,
    Page<TeamsClarification> Clarifications, Page<ReportSummary> Reports, bool Reviewer);
public sealed record TeamsConversationModel(TeamsContext Context, TeamsFilters Filters, int Offset);

[Authorize(Policy = WorkspaceAuth.BrowserRead)]
[Route("teams")]
public sealed class TeamsController(ITeamsRead read, TeamsAdministration admin, TeamsSync sync, RequestIntake intake,
    TeamsConfiguration config, WorkspaceMode mode, IWorkspaceIdentity identity, ReadWorkspace workspace,
    IAuthorizationService permissions, TimeProvider clock, ILogger<TeamsController> log) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(Guid? discover, int offset, string? status, CancellationToken token)
    {
        var administrator = (await permissions.AuthorizeAsync(User, WorkspaceAuth.TeamsAdmin)).Succeeded;
        TeamsDiscovery? discovery = null;
        if (administrator && discover is { } id)
        {
            try { discovery = await admin.DiscoverAsync(id, token); }
            catch (Exception ex) when (ex is TeamsGraphException or HttpRequestException or TaskCanceledException)
            { status = "DiscoveryUnavailable"; }
        }
        return View(new TeamsMonitorModel(config.Delegated, config.Application, mode.Synthetic, administrator,
            administrator ? await admin.AccountsAsync(token) : [],
            await read.ConversationsAsync(offset, 10, token), await read.RunsAsync(null, 0, 10, token), discovery, status));
    }

    [HttpPost("connect"), Authorize(Policy = WorkspaceAuth.TeamsAdmin), ValidateAntiForgeryToken]
    public async Task<IActionResult> Connect(string kind, CancellationToken token)
    {
        if (mode.Synthetic && kind == "demo")
        {
            await admin.ConnectAsync(TeamsConnectionKind.Demo, "Synthetic Teams account", null, token);
            return Back("Connected");
        }
        if (config.Application && kind == "rsc")
        {
            await admin.ConnectAsync(TeamsConnectionKind.ResourceSpecific, "Resource-specific Teams application", null, token);
            return Back("Connected");
        }
        if (!config.Delegated || kind != "delegated" || identity.Subject is not { } owner) return NotFound();
        var properties = new AuthenticationProperties { RedirectUri = "/teams/connected" };
        properties.Items["teams_owner"] = $"{owner.TenantId:N}/{owner.ObjectId:N}";
        return Challenge(properties, TeamsConfiguration.OAuth);
    }

    [HttpGet("connected"), Authorize(Policy = WorkspaceAuth.TeamsAdmin)]
    public async Task<IActionResult> Connected(CancellationToken token)
    {
        if (!config.Delegated || identity.Subject is not { } owner) return NotFound();
        var ticket = await HttpContext.AuthenticateAsync(TeamsConfiguration.Ticket);
        await HttpContext.SignOutAsync(TeamsConfiguration.Ticket);
        if (!ticket.Succeeded || ticket.Principal is not { } person || ticket.Properties is not { } values
            || !Guid.TryParse(person.FindFirstValue("tid"), out var tenant) || tenant != owner.TenantId
            || !Guid.TryParse(person.FindFirstValue("oid"), out var actor) || actor != owner.ObjectId
            || values.GetTokenValue("access_token") is not { Length: > 0 } access)
            return Back("AuthorizationFailed");
        var expiry = DateTimeOffset.TryParse(values.GetTokenValue("expires_at"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : clock.GetUtcNow().AddMinutes(5);
        await admin.ConnectAsync(TeamsConnectionKind.Delegated, TeamsText.Safe(person.FindFirstValue("name") ?? "Teams account", 170),
            new(access, values.GetTokenValue("refresh_token"), expiry), token);
        return Back("Connected");
    }

    [HttpPost("select"), Authorize(Policy = WorkspaceAuth.TeamsAdmin), ValidateAntiForgeryToken]
    public async Task<IActionResult> Select(Guid account, string? source, int history = 30, int minutes = 15,
        bool scheduled = false, CancellationToken token = default)
    {
        if (!ModelState.IsValid || source is null) return BadRequest();
        try { return Back(await admin.SelectAsync(account, source, history, minutes, scheduled, token) ? "Selected" : "Unavailable"); }
        catch (Exception ex) when (ex is TeamsGraphException or HttpRequestException or TaskCanceledException)
        { return Back("DiscoveryUnavailable"); }
    }

    [HttpPost("disconnect"), Authorize(Policy = WorkspaceAuth.TeamsAdmin), ValidateAntiForgeryToken]
    public async Task<IActionResult> Disconnect(Guid account, CancellationToken token) =>
        Back(await admin.DisconnectAsync(account, token) ? "Disconnected" : "Unavailable");

    [HttpPost("{id:guid}/disable"), Authorize(Policy = WorkspaceAuth.TeamsAdmin), ValidateAntiForgeryToken]
    public async Task<IActionResult> Disable(Guid id, CancellationToken token) =>
        Back(await admin.DisableAsync(id, token) ? "Disabled" : "Unavailable");

    [HttpPost("{id:guid}/purge"), Authorize(Policy = WorkspaceAuth.TeamsAdmin), ValidateAntiForgeryToken]
    public async Task<IActionResult> Purge(Guid id, CancellationToken token) =>
        Back(await admin.PurgeAsync(id, token) ? "Purged" : "Unavailable");

    [HttpPost("{id:guid}/sync"), Authorize(Policy = WorkspaceAuth.TeamsAdmin), ValidateAntiForgeryToken]
    public async Task<IActionResult> Synchronize(Guid id, CancellationToken token) =>
        Back((await sync.ManualAsync(id, token)).State);

    [HttpGet("conversation/{id:guid}")]
    public async Task<IActionResult> Conversation(Guid id, string? text, string? author, DateTimeOffset? from, DateTimeOffset? to,
        string? requestId, string? reportId, RequestCategory? category, int offset, CancellationToken token)
    {
        var filters = new TeamsFilters(text, author, from, to, requestId, reportId, category);
        var context = await read.ContextAsync(id, filters, offset, 10, token);
        return context is null ? Denied() : View(new TeamsConversationModel(context, filters, offset));
    }

    [HttpGet("message/{id:guid}")]
    public async Task<IActionResult> Message(Guid id, CancellationToken token) =>
        await read.MessageAsync(id, token) is { } item ? View(item) : Denied();

    [HttpGet("message/{id:guid}/preview/{attachment:guid}")]
    public async Task<IActionResult> Preview(Guid id, Guid attachment, CancellationToken token)
    {
        try
        {
            var image = await admin.PreviewAsync(id, attachment, token);
            return image is null ? Denied() : File(image.Content, image.ContentType, enableRangeProcessing: false);
        }
        catch (Exception ex) when (ex is TeamsGraphException or HttpRequestException or TaskCanceledException)
        {
            return Denied();
        }
    }

    [HttpGet("inbox")]
    public async Task<IActionResult> Inbox(string? report, int offset, CancellationToken token) =>
        View(new TeamsInboxModel(await read.RequestsAsync(report, offset, 10, token), report));

    [HttpGet("request/{id}")]
    public async Task<IActionResult> RequestItem(string id, CancellationToken token)
    {
        var item = await read.RequestAsync(id, token);
        if (item is null) return Denied();
        return View(new TeamsRequestModel(item, await read.RequestMessagesAsync(id, 0, 10, token),
            await read.ClarificationsAsync(id, 0, 10, token), await workspace.ReportsAsync(0, 20, token),
            (await permissions.AuthorizeAsync(User, WorkspaceAuth.BrowserReview)).Succeeded));
    }

    [HttpPost("request/{id}"), Authorize(Policy = WorkspaceAuth.BrowserReview), ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateRequest(string id, int version, IntakeAction action, RequestCategory? category,
        string? report, string? mergeInto, DateOnly? effectiveDate, CancellationToken token)
    {
        if (!ModelState.IsValid || !Request.Form.ContainsKey("action")) return BadRequest();
        return await intake.UpdateAsync(id, version, action, category, report, mergeInto, effectiveDate, token)
            ? RedirectToAction(nameof(RequestItem), new { id }) : Conflict("The request changed or the action was unavailable.");
    }

    private IActionResult Back(string status) => RedirectToAction(nameof(Index), new { status });
    private IActionResult Denied()
    {
        log.LogWarning("Teams browser resource unavailable; trace {TraceId}", HttpContext.TraceIdentifier);
        return NotFound();
    }
}