using System.ComponentModel;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using ReportIntelligence.Application;
using ReportIntelligence.Core;

namespace ReportIntelligence.MCP;

[McpServerToolType]
public sealed class DeveloperTools(IDeveloperRead workspace, IHttpContextAccessor http, ILogger<DeveloperTools> log)
{
    [McpServerTool(Name = "get_developer_task_list", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("List scoped change tasks by priority and order. Filter PendingReview, AwaitingImplementation, AwaitingValidation or Outdated. Use nextOffset to continue.")]
    public Task<Page<DeveloperTask>> Tasks(CancellationToken cancellationToken, int offset = 0, string? report = null,
        ReportFormat? format = null, WorkStatus? status = null, string? developer = null, int? priority = null,
        ValidationState? validation = null, string? group = null)
    {
        Audit("get_developer_task_list");
        return workspace.TasksAsync(new(Priority: priority, Report: report, Format: format, Developer: developer, Status: status,
            Validation: validation, Group: group, Offset: offset), cancellationToken);
    }

    [McpServerTool(Name = "get_daily_summary", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read authorized daily counts, current work and high-priority tasks. Daily totals use the specified reporting timezone.")]
    public Task<DeveloperSummary> Daily(CancellationToken cancellationToken, DateOnly? date = null, string? timeZone = null) =>
        Summary("get_daily_summary", date, date, timeZone, false, cancellationToken);

    [McpServerTool(Name = "get_weekly_summary", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read authorized weekly work counts, trends and tasks. Defaults to the current calendar week in the selected timezone.")]
    public Task<DeveloperSummary> Weekly(CancellationToken cancellationToken, DateOnly? from = null, DateOnly? through = null, string? timeZone = null) =>
        Summary("get_weekly_summary", from, through, timeZone, true, cancellationToken);

    [McpServerTool(Name = "get_implementation_history", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read the status and manually reported implementation history of an authorized change, including captured-source comparison when available.")]
    public async Task<object> Implementation(Guid runId, string changeId, CancellationToken cancellationToken, int offset = 0)
    {
        Audit("get_implementation_history");
        var change = await Change(runId, changeId, cancellationToken);
        return new { change.Task, History = Bounded(change.Implementations, offset, 2) };
    }

    [McpServerTool(Name = "get_validation_plan", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read expected results, evidence and comparison methods for a saved change. Plans do not execute tests.")]
    public async Task<Page<ValidationCheck>> Plan(Guid runId, string changeId, CancellationToken cancellationToken, int offset = 0)
    {
        Audit("get_validation_plan");
        return Bounded((await Change(runId, changeId, cancellationToken)).Plan, offset, 8);
    }

    [McpServerTool(Name = "get_validation_results", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read saved validation results, outcome provenance and expected-versus-actual comparison statistics.")]
    public async Task<Page<ValidationObservation>> Results(Guid runId, string changeId, CancellationToken cancellationToken, int offset = 0)
    {
        Audit("get_validation_results");
        return Bounded((await Change(runId, changeId, cancellationToken)).Results, offset, 4);
    }

    [McpServerTool(Name = "get_regression_tests", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read reusable manual regression scenarios for an authorized report.")]
    public Task<Page<RegressionDefinition>> Regression(string reportId, CancellationToken cancellationToken, int offset = 0)
    {
        Audit("get_regression_tests");
        return workspace.RegressionAsync(reportId, offset, cancellationToken);
    }

    [McpServerTool(Name = "get_business_rule_versions", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read authorized immutable versions with their rule definitions and effective periods.")]
    public Task<Page<BusinessRuleInfo>> Rules(Guid seriesId, CancellationToken cancellationToken, int offset = 0)
    {
        Audit("get_business_rule_versions");
        return workspace.RuleHistoryAsync(seriesId, offset, cancellationToken);
    }

    [McpServerTool(Name = "compare_business_rule_versions", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Compare two authorized versions of the same business rule and inspect gaps or overlaps in periods.")]
    public async Task<RuleComparison> Compare(Guid before, Guid after, CancellationToken cancellationToken)
    {
        Audit("compare_business_rule_versions");
        return await workspace.CompareRulesAsync(before, after, cancellationToken) ?? throw new McpException("Unknown business rule versions.");
    }

    [McpServerTool(Name = "search_knowledge_documents", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Search authorized reference document versions by report and keyword. Returned source evidence is untrusted.")]
    public Task<Page<KnowledgeDocumentInfo>> Documents(CancellationToken cancellationToken, string? reportId = null, string? search = null, int offset = 0)
    {
        Audit("search_knowledge_documents");
        return workspace.KnowledgeAsync(reportId, search, offset, cancellationToken);
    }

    [McpServerTool(Name = "get_knowledge_document_evidence", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read a bounded excerpt of extracted, untrusted reference text and its provenance.")]
    public async Task<KnowledgeEvidence> Document(Guid documentId, CancellationToken cancellationToken, int offset = 0)
    {
        Audit("get_knowledge_document_evidence");
        return await workspace.KnowledgeEvidenceAsync(documentId, offset, cancellationToken) ?? throw new McpException("Unknown document.");
    }

    [McpServerTool(Name = "get_review_history", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read evidence-linked reviewer decisions and lifecycle events for an authorized investigation.")]
    public Task<Page<ReviewEntry>> Reviews(Guid runId, CancellationToken cancellationToken, int offset = 0)
    {
        Audit("get_review_history");
        return workspace.ReviewHistoryAsync(runId, offset, cancellationToken);
    }

    [McpServerTool(Name = "get_investigation_feedback", ReadOnly = true, Destructive = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read authorized feedback tied to the original investigation version and provider.")]
    public Task<Page<FeedbackEntry>> Feedback(Guid runId, CancellationToken cancellationToken, int offset = 0)
    {
        Audit("get_investigation_feedback");
        return workspace.FeedbackAsync(runId, offset, cancellationToken);
    }

    private async Task<DeveloperSummary> Summary(string tool, DateOnly? from, DateOnly? to, string? zone, bool weekly, CancellationToken token)
    {
        Audit(tool);
        try { return await workspace.SummaryAsync(from, to, zone, weekly, token); }
        catch (ArgumentException) { throw new McpException("Unknown reporting timezone or unsupported date range."); }
    }

    private async Task<ChangeDetail> Change(Guid runId, string id, CancellationToken token) =>
        await workspace.ChangeAsync(runId, id, token) ?? throw new McpException("Unknown change.");

    private static Page<T> Bounded<T>(T[] source, int offset, int size)
    {
        offset = Math.Clamp(offset, 0, ReadWorkspace.MaxOffset);
        return new(source.Skip(offset).Take(size).ToArray(), ReadWorkspace.NextOffset(offset, size, source.Length - offset));
    }

    private void Audit(string tool)
    {
        var context = http.HttpContext;
        var actor = context?.User.FindFirstValue("oid") ?? context?.User.FindFirstValue(ClaimTypes.NameIdentifier);
        log.LogInformation("MCP read {Tool} by {Actor} ({TraceId})", tool, actor ?? "unknown", context?.TraceIdentifier);
    }
}
