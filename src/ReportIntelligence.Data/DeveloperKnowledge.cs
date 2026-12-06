using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Application;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

public sealed record KnowledgeImport(string Title, string Report, Guid? Series, int PreviousVersion, Guid? Rule,
    Guid? Investigation, string Format, string Text, string Fingerprint, bool Incomplete);

public sealed partial class DeveloperWorkspace
{
    public async Task<bool> ImportAsync(KnowledgeImport input, CancellationToken token)
    {
        if (Subject is not { } actor || !Id(input.Report) || string.IsNullOrWhiteSpace(input.Title) || !Safe(input.Title, 140) ||
            input.Text is not { Length: > 0 and <= 60000 } || input.Fingerprint.Length != 64 ||
            !input.Fingerprint.All(char.IsAsciiHexDigit) || input.Format is not ("md" or "txt" or "sql" or "xml" or "json" or "docx" or "xlsx" or "pdf") ||
            !await KnowledgeScope(input.Report, input.Rule, input.Investigation, token)) return false;
        var previous = input.Series is { } id
            ? await db.KnowledgeDocuments.Where(x => x.Tenant == actor.TenantId && x.Series == id)
                .OrderByDescending(x => x.Version).FirstOrDefaultAsync(token) : null;
        if (input.Series.HasValue && (previous is null || previous.Version != input.PreviousVersion || previous.ReportId != input.Report ||
                !await KnowledgeScope(previous.ReportId, previous.Rule, previous.Investigation, token))) return false;
        db.KnowledgeDocuments.Add(new()
        {
            Tenant = actor.TenantId, Owner = actor.ObjectId, Series = previous?.Series ?? Guid.NewGuid(), Version = (previous?.Version ?? 0) + 1,
            Title = input.Title, ReportId = input.Report, Rule = input.Rule, Investigation = input.Investigation, Created = clock.GetUtcNow(),
            Text = Clean(input.Text, 60000)!, Fingerprint = input.Fingerprint, Format = input.Format, Incomplete = input.Incomplete
        });
        return await Save(token);
    }

    public async Task<Page<KnowledgeDocumentInfo>> KnowledgeAsync(string? report, string? search, int offset, CancellationToken token)
    {
        if (Subject is not { } actor || report is not null && !Id(report) || search?.Length > 100) return new([], null);
        var query = db.KnowledgeDocuments.AsNoTracking().Where(x => x.Tenant == actor.TenantId && (report == null || x.ReportId == report));
        if (!mode.Synthetic)
        {
            var permitted = (await grants.ReportIdsAsync(token)).ToArray();
            query = query.Where(x => permitted.Contains(x.ReportId));
        }
        if (!string.IsNullOrWhiteSpace(search)) query = query.Where(x => x.Title.Contains(search) || x.Text.Contains(search));
        var rows = await query.OrderByDescending(x => x.Created).ThenBy(x => x.Id).Take(100).ToListAsync(token);
        var result = new List<KnowledgeDocumentInfo>();
        foreach (var row in rows)
            if (await KnowledgeScope(row.ReportId, row.Rule, row.Investigation, token)) result.Add(row.Info());
        return Slice(result, offset, 10);
    }

    public async Task<KnowledgeEvidence?> KnowledgeEvidenceAsync(Guid id, int offset, CancellationToken token)
    {
        if (Subject is not { } actor) return null;
        var row = await db.KnowledgeDocuments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.Tenant == actor.TenantId, token);
        if (row is null || !await KnowledgeScope(row.ReportId, row.Rule, row.Investigation, token)) return null;
        offset = Math.Clamp(offset, 0, row.Text.Length);
        var length = Math.Min(6000, row.Text.Length - offset);
        return new(row.Info(), row.Text.Substring(offset, length), offset + length < row.Text.Length ? offset + length : null);
    }

    private async Task<bool> KnowledgeScope(string report, Guid? rule, Guid? run, CancellationToken token) =>
        await reports.OverviewAsync(report, null, token) is not null &&
        (rule is null || (await RuleInfo(rule.Value, token))?.ReportId == report) &&
        (run is null || (await LoadAsync(run.Value, token))?.Run.ReportId == report);

    private async Task<BusinessRuleInfo?> RuleInfo(Guid id, CancellationToken token)
    {
        if (Subject is not { } actor) return null;
        var row = await db.AiRules.AsNoTracking().SingleOrDefaultAsync(x => x.Tenant == actor.TenantId && x.Id == id, token);
        return row is not null && await ai.RuleScopeVisible(row.ReportId, row.ComponentId, row.TechnicalObjectId, token) ? row.Info() : null;
    }

    public async Task<Page<BusinessRuleInfo>> RuleHistoryAsync(Guid series, int offset, CancellationToken token)
    {
        if (Subject is not { } actor) return new([], null);
        var rows = await db.AiRules.AsNoTracking().Where(x => x.Tenant == actor.TenantId && x.Series == series)
            .OrderByDescending(x => x.Version).Take(100).ToListAsync(token);
        var visible = new List<BusinessRuleInfo>();
        foreach (var row in rows)
            if (await ai.RuleScopeVisible(row.ReportId, row.ComponentId, row.TechnicalObjectId, token)) visible.Add(row.Info());
        return Slice(visible, offset, 8);
    }

    public async Task<RuleComparison?> CompareRulesAsync(Guid before, Guid after, CancellationToken token)
    {
        var original = await RuleInfo(before, token);
        var revised = await RuleInfo(after, token);
        if (original is null || revised is null || original.Series != revised.Series) return null;
        var changes = new List<string>();
        if (original.Title != revised.Title) changes.Add("Title changed");
        if (original.Description != revised.Description) changes.Add("Description changed");
        if (original.Calculation != revised.Calculation) changes.Add("Calculation changed");
        if (original.Starts != revised.Starts || original.Ends != revised.Ends) changes.Add("Effective period changed");
        if (original.Approved != revised.Approved) changes.Add("Approval changed");
        if (original.ComponentId != revised.ComponentId || original.TechnicalObjectId != revised.TechnicalObjectId) changes.Add("Association changed");
        if (original.Ends is { } end && revised.Starts is { } start)
        {
            if (end >= start) changes.Add("Effective periods overlap");
            else if (start.DayNumber - end.DayNumber > 1) changes.Add("There is a gap between the effective periods");
        }
        return new(original, revised, changes.ToArray());
    }
}
