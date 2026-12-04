using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ReportIntelligence.Application;
using ReportIntelligence.Core;

namespace ReportIntelligence.API;

public static class ReportApi
{
    public static void AddReportApi(this IServiceCollection services) => services.AddOpenApi();

    public static void MapReportApi(this IEndpointRouteBuilder endpoints, string policy)
    {
        var api = endpoints.MapGroup("/api/v1").RequireAuthorization(policy).RequireRateLimiting("machine");
        api.MapTeamsApi();
        api.MapGet("/status", (ReadWorkspace workspace) => workspace.Status);
        api.MapGet("/reports", (ReadWorkspace workspace, CancellationToken token, int offset = 0, int limit = 10) =>
            workspace.ReportsAsync(offset, limit, token));
        api.MapGet("/reports/{id}", async (ReadWorkspace workspace, string id, CancellationToken token) =>
            await workspace.ReportAsync(id, token) is { } report ? Results.Ok(report) : Results.NotFound())
            .Produces<ReportInspection>().Produces(StatusCodes.Status404NotFound);
        api.MapGet("/requests", (ReadWorkspace workspace, CancellationToken token, int offset = 0, int limit = 10) =>
            workspace.RequestsAsync(offset, limit, token));
        api.MapGet("/requests/{id}", async (ReadWorkspace workspace, string id, CancellationToken token) =>
            await workspace.InvestigationAsync(id, token) is { } request ? Results.Ok(request) : Results.NotFound())
            .Produces<Investigation>().Produces(StatusCodes.Status404NotFound);
        endpoints.MapOpenApi().RequireAuthorization(policy).RequireRateLimiting("machine");
    }
}