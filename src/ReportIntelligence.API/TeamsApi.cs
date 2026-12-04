using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ReportIntelligence.Application;

namespace ReportIntelligence.API;

public static class TeamsApi
{
    public static void MapTeamsApi(this RouteGroupBuilder api)
    {
        var teams = api.MapGroup("/teams");
        teams.MapGet("/conversations", (ITeamsRead read, CancellationToken token, int offset = 0, int limit = 10) =>
            read.ConversationsAsync(offset, limit, token));
        teams.MapGet("/conversations/{id:guid}", async (ITeamsRead read, Guid id, CancellationToken token, int offset = 0, int limit = 10) =>
            await read.ContextAsync(id, new(), offset, limit, token) is { } context ? Results.Ok(context) : Results.NotFound());
        teams.MapGet("/messages", (ITeamsRead read, CancellationToken token, Guid? conversation = null, string? text = null,
            string? author = null, DateTimeOffset? from = null, DateTimeOffset? to = null, string? report = null,
            string? request = null, RequestCategory? category = null, int offset = 0, int limit = 10) =>
            read.MessagesAsync(conversation, new(text, author, from, to, request, report, category), offset, limit, token));
        teams.MapGet("/messages/{id:guid}", async (ITeamsRead read, Guid id, CancellationToken token) =>
            await read.MessageAsync(id, token) is { } message ? Results.Ok(message) : Results.NotFound());
        teams.MapGet("/requests", (ITeamsRead read, CancellationToken token, string? report = null, int offset = 0, int limit = 10) =>
            read.RequestsAsync(report, offset, limit, token));
        teams.MapGet("/requests/{id}", async (ITeamsRead read, string id, CancellationToken token) =>
            await read.RequestAsync(id, token) is { } request ? Results.Ok(request) : Results.NotFound());
        teams.MapGet("/requests/{id}/messages", (ITeamsRead read, string id, CancellationToken token, int offset = 0, int limit = 10) =>
            read.RequestMessagesAsync(id, offset, limit, token));
        teams.MapGet("/requests/{id}/clarifications", (ITeamsRead read, string id, CancellationToken token, int offset = 0, int limit = 10) =>
            read.ClarificationsAsync(id, offset, limit, token));
        teams.MapGet("/runs", (ITeamsRead read, CancellationToken token, Guid? conversation = null, int offset = 0, int limit = 10) =>
            read.RunsAsync(conversation, offset, limit, token));
    }
}