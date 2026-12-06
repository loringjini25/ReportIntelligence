using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReportIntelligence.Application;
using ReportIntelligence.Core;
using ReportIntelligence.Data;

namespace ReportIntelligence.Web;

public sealed record AiCenterModel(Page<AiRunInfo> Runs, Investigation? Request, IReadOnlyList<AiProviderStatus> Providers, bool CanReview);
public sealed record AiDetailsModel(AiRunResults Result, Page<AgentExecutionResult> Stages, Page<AiEvidence> Evidence,
    Page<AiUsageInfo> Usage, bool CanReview, string? Title);
public sealed record AiRulesModel(Page<BusinessRuleInfo> Rules, BusinessRuleInfo? Edit, bool CanAdmin, string? Report, string? Search);

[Authorize(Policy = WorkspaceAuth.BrowserRead)]
public sealed class AiInvestigationController(AiInvestigations ai, IInvestigationReader requests, IAuthorizationService authorization) : Controller
{
    [HttpGet("/ai/investigations")]
    public async Task<IActionResult> Index(string? request, AiRunState? state, int offset, CancellationToken token)
    {
        var detail = request is null ? null : await requests.FindAsync(request, token);
        if (request is not null && detail is null) return NotFound();
        return View(new AiCenterModel(await ai.RunsAsync(request, state, offset, token), detail, await ai.ProvidersAsync(token),
            await Allowed(WorkspaceAuth.BrowserReview)));
    }

    [HttpGet("/ai/investigations/{id:guid}")]
    public async Task<IActionResult> Run(Guid id, int stages, int evidence, int usage, CancellationToken token)
    {
        var result = await ai.ResultsAsync(id, token);
        if (result is null) return NotFound();
        return View(new AiDetailsModel(result, await ai.StagesAsync(id, stages, token), await ai.EvidenceAsync(id, evidence, token),
            await ai.UsageAsync(id, usage, token), await Allowed(WorkspaceAuth.BrowserReview),
            (await requests.FindAsync(result.Run.RequestId, token))?.Request.Title));
    }

    [HttpPost("/ai/investigations/start")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = WorkspaceAuth.BrowserReview)]
    public async Task<IActionResult> Start(string request, AiScope scope, string? component, string provider, DateOnly? reportingDate, CancellationToken token) =>
        ModelState.IsValid && await ai.StartAsync(request, scope, component, provider, token, reportingDate) is { } run
            ? RedirectToAction(nameof(Run), new { id = run.Id }) : Conflict("The investigation could not be queued. Check request access, scope, and provider availability.");

    [HttpPost("/ai/investigations/{id:guid}/action")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = WorkspaceAuth.BrowserReview)]
    public async Task<IActionResult> Act(Guid id, AiAction action, CancellationToken token) =>
        ModelState.IsValid && await ai.ActAsync(id, action, token)
            ? RedirectToAction(nameof(Run), new { id }) : Conflict("The action is unavailable for this investigation version.");

    [HttpGet("/ai/providers")]
    [Authorize(Policy = WorkspaceAuth.ReportsAdmin)]
    public async Task<IActionResult> Providers(CancellationToken token) => View(await ai.ProvidersAsync(token));

    [HttpPost("/ai/providers")]
    [Authorize(Policy = WorkspaceAuth.ReportsAdmin)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ProviderAction(string provider, string operation, CancellationToken token)
    {
        if (!ModelState.IsValid) return BadRequest();
        if (operation == "Probe")
        {
            TempData["AiProviderResult"] = await ai.ProbeAsync(provider, token) switch
            {
                true => "The configured model is listed by the provider.",
                false => "The provider did not confirm the configured model.",
                null => "Model discovery is unavailable for this configuration."
            };
        }
        else if (operation is not ("Enable" or "Disable") || !await ai.SetProviderAsync(provider, operation == "Enable", token)) return Conflict();
        return RedirectToAction(nameof(Providers));
    }

    [HttpGet("/ai/business-rules")]
    public async Task<IActionResult> BusinessRules(string? report, string? search, int offset, Guid? edit, CancellationToken token)
    {
        var rules = await ai.RulesAsync(report, search, offset, token);
        var admin = await Allowed(WorkspaceAuth.ReportsAdmin);
        return View(new AiRulesModel(rules, admin ? rules.Items.FirstOrDefault(x => x.Id == edit) : null, admin, report, search));
    }

    [HttpPost("/ai/business-rules")]
    [Authorize(Policy = WorkspaceAuth.ReportsAdmin)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveRule(BusinessRuleDraft draft, CancellationToken token) =>
        ModelState.IsValid && await ai.SaveRuleAsync(draft, token)
            ? RedirectToAction(nameof(BusinessRules), new { report = draft.ReportId }) : Conflict("Check the source, effective dates, and rule version.");

    private async Task<bool> Allowed(string policy) => (await authorization.AuthorizeAsync(User, policy)).Succeeded;
}
