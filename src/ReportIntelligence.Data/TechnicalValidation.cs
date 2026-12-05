using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.Data;

public sealed partial class TechnicalEngine
{
    public async Task<IReadOnlyList<(string Id, ValidationOperation Operation)>> ValidationOptionsAsync(Guid sourceId, CancellationToken token)
    {
        var source = await RequireSource(sourceId, false, token);
        if (source.Kind != TechnicalKind.SqlServer || source.Environment is not ("Development" or "Test")
            || ProfileFor(source) is not { Environment: "Development" or "Test", Validation: { Enabled: true } validation }) return [];
        var objects = await ObjectRows([sourceId], false).AsNoTracking().ToArrayAsync(token);
        return validation.Operations.Where(x => objects.Any(o => o.Scope == x.Schema && o.Name == x.Table
            && o.Kind == "USER_TABLE" && InProfile(source, o))).Select(x => (x.Id, x.Operation)).ToArray();
    }

    public async Task<string> ValidateAsync(Guid sourceId, string operationId, DateOnly? from, DateOnly? to,
        IApprovedValidationProvider validation, CancellationToken token)
    {
        var source = await RequireSource(sourceId, false, token);
        var allowed = await ValidationOptionsAsync(sourceId, token);
        if (!allowed.Any(x => x.Id == operationId)) throw new UnauthorizedAccessException();
        var result = "";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        await Run(source, "Approved validation", async profile =>
        {
            var operation = profile.Validation!.Operations.Single(x => x.Id == operationId);
            result = await validation.ReadAsync(profile, operation, from, to, timeout.Token);
        }, token);
        return result;
    }
}
