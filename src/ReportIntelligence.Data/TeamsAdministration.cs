using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Application;

namespace ReportIntelligence.Data;

public sealed record TeamsAccount(Guid Id, string Name, TeamsConnectionKind Kind, bool Connected);
public sealed record TeamsDiscovery(Guid Account, IReadOnlyList<TeamsSource> Sources);
public sealed record TeamsRscSources(IReadOnlyList<TeamsSource> Items);

public sealed class TeamsAdministration(WorkspaceDb db, TeamsConversationAccess access, WorkspaceMode mode,
    ITeamsGraph graph, TeamsGraphAccess credentials, TeamsRscSources approvedSources, TimeProvider clock)
{
    public async Task<IReadOnlyList<TeamsAccount>> AccountsAsync(CancellationToken token) =>
        await access.OwnedConnections().OrderBy(x => x.Name).Select(x => new TeamsAccount(x.Id, x.Name, x.Kind, x.Connected)).ToListAsync(token);

    public async Task ConnectAsync(TeamsConnectionKind kind, string name, GraphCredential? credential, CancellationToken token)
    {
        if (access.Subject is not { } subject || (kind == TeamsConnectionKind.Demo) != mode.Synthetic
            || kind == TeamsConnectionKind.Delegated && credential is null
            || kind == TeamsConnectionKind.ResourceSpecific && approvedSources.Items.Count == 0)
            throw new InvalidOperationException("ConnectionUnavailable");

        var connection = await access.OwnedConnections().SingleOrDefaultAsync(x => x.Kind == kind, token);
        if (connection is null)
        {
            connection = new() { OwnerId = subject.ObjectId, TenantId = subject.TenantId, Kind = kind };
            db.TeamsConnections.Add(connection);
        }
        connection.Name = name[..Math.Min(170, name.Length)];
        connection.Connected = true;
        connection.ProtectedCredential = credential is null ? null : credentials.Protect(credential);
        connection.Revision++;
        await db.SaveChangesAsync(token);
    }

    public async Task<TeamsDiscovery?> DiscoverAsync(Guid account, CancellationToken token)
    {
        var connection = await access.OwnedConnections().SingleOrDefaultAsync(x => x.Id == account && x.Connected, token);
        if (connection is null) return null;
        var credential = await credentials.TokenAsync(connection, token);
        if (connection.Kind != TeamsConnectionKind.ResourceSpecific)
            return new(account, await graph.DiscoverAsync(credential, token));
        var sources = new List<TeamsSource>();
        foreach (var source in approvedSources.Items)
        {
            try { await graph.ProbeAsync(source, credential, token); sources.Add(source); }
            catch (TeamsGraphException ex) when (ex.Message is "Graph403" or "Graph404") { }
        }
        return new(account, sources);
    }

    public async Task<bool> SelectAsync(Guid account, string key, int history, int minutes, bool scheduled, CancellationToken token)
    {
        if (history is < 1 or > 365 || minutes is < 5 or > 1440 || key.Length > 500) return false;
        var found = await DiscoverAsync(account, token);
        var source = found?.Sources.FirstOrDefault(x => x.Key == key);
        if (source is null || access.Subject is not { } subject) return false;
        var connection = await access.OwnedConnections().SingleOrDefaultAsync(x => x.Id == account && x.Connected, token);
        if (connection is null) return false;
        connection.Revision++;
        var current = await access.Managed().SingleOrDefaultAsync(x => x.ConnectionId == account && x.SourceKey == key, token);
        if (current is null)
        {
            current = new() { ConnectionId = account, SourceKey = key, ExternalId = source.ExternalId, TeamId = source.TeamId, Kind = source.Kind };
            db.TeamsConversations.Add(current);
            db.ConversationResourceGrants.Add(new() { ConversationId = current.Id, TenantId = subject.TenantId, ObjectId = subject.ObjectId });
        }
        if (current.LeaseUntil > clock.GetUtcNow()) return false;
        if (current.HistoryDays != history)
        {
            var checkpoint = await db.SynchronizationCheckpoints.FindAsync([current.Id], token);
            if (checkpoint is not null) db.Remove(checkpoint);
        }
        current.Name = source.Name;
        current.HistoryDays = history;
        current.IntervalMinutes = minutes;
        current.Enabled = true;
        current.Scheduled = scheduled;
        current.NextDue = scheduled ? clock.GetUtcNow().AddMinutes(minutes) : null;
        current.Revision++;
        return await TrySaveAsync(token);
    }

    public async Task<bool> DisableAsync(Guid conversation, CancellationToken token)
    {
        var row = await access.Managed().SingleOrDefaultAsync(x => x.Id == conversation, token);
        if (row is null) return false;
        await Disable(row, token);
        return await TrySaveAsync(token);
    }

    public async Task<bool> DisconnectAsync(Guid account, CancellationToken token)
    {
        var connection = await access.OwnedConnections().SingleOrDefaultAsync(x => x.Id == account, token);
        if (connection is null) return false;
        connection.Connected = false;
        connection.ProtectedCredential = null;
        connection.Revision++;
        var conversations = await access.Managed().Where(x => x.ConnectionId == account).ToListAsync(token);
        foreach (var conversation in conversations) await Disable(conversation, token);
        return await TrySaveAsync(token);
    }

    public async Task<bool> PurgeAsync(Guid conversation, CancellationToken token)
    {
        var row = await access.Managed().SingleOrDefaultAsync(x => x.Id == conversation && !x.Enabled, token);
        if (row is null || row.LeaseUntil > clock.GetUtcNow()) return false;
        var requestRows = await db.TeamsRequestDetails.Where(x => x.ConversationId == row.Id).ToListAsync(token);
        var requests = requestRows.Select(x => x.InvestigationId).ToArray();
        var messageRows = await db.TeamsMessages.Where(x => x.ConversationId == row.Id).ToListAsync(token);
        var messages = messageRows.Select(x => x.Id).ToArray();
        db.RemoveRange(await db.RequestClarifications.Where(x => requests.Contains(x.InvestigationId)).ToListAsync(token));
        db.RemoveRange(await db.RequestClassificationResults.Where(x => requests.Contains(x.InvestigationId)).ToListAsync(token));
        db.RemoveRange(await db.ChangeRequestMessages.Where(x => requests.Contains(x.InvestigationId)).ToListAsync(token));
        db.RemoveRange(await db.Reviews.Where(x => requests.Contains(x.InvestigationId)).ToListAsync(token));
        db.RemoveRange(await db.Investigations.Where(x => requests.Contains(x.Id)).ToListAsync(token));
        db.RemoveRange(requestRows);
        db.RemoveRange(await db.TeamsMessageAttachments.Where(x => messages.Contains(x.MessageId)).ToListAsync(token));
        db.RemoveRange(await db.TeamsMessageVersions.Where(x => messages.Contains(x.MessageId)).ToListAsync(token));
        db.RemoveRange(messageRows);
        var checkpoint = await db.SynchronizationCheckpoints.FindAsync([row.Id], token);
        if (checkpoint is not null) db.Remove(checkpoint);
        db.RemoveRange(await db.SynchronizationRuns.Where(x => x.ConversationId == row.Id).ToListAsync(token));
        row.Revision++;
        return await TrySaveAsync(token);
    }

    public async Task<TeamsImage?> PreviewAsync(Guid message, Guid attachment, CancellationToken token)
    {
        var row = await db.TeamsMessages.SingleOrDefaultAsync(x => x.Id == message && x.Deleted == null
            && access.Managed().Any(c => c.Id == x.ConversationId), token);
        if (row is null) return null;
        var file = await db.TeamsMessageAttachments.SingleOrDefaultAsync(x =>
            x.Id == attachment && x.MessageId == message && x.Version == row.Version && x.Hosted, token);
        if (file is null) return null;
        var conversation = await access.Managed().SingleAsync(x => x.Id == row.ConversationId, token);
        var account = await access.OwnedConnections().SingleOrDefaultAsync(x => x.Id == conversation.ConnectionId && x.Connected, token);
        if (account is null || account.Kind == TeamsConnectionKind.ResourceSpecific && conversation.Kind != TeamsKind.Channel) return null;
        return await graph.HostedImageAsync(conversation.Source(), await credentials.TokenAsync(account, token),
            row.ExternalId, row.ParentId, file.ExternalId, token);
    }

    private async Task<bool> TrySaveAsync(CancellationToken token)
    {
        try { await db.SaveChangesAsync(token); return true; }
        catch (DbUpdateConcurrencyException) { return false; }
    }

    private async Task Disable(TeamsConversation conversation, CancellationToken token)
    {
        conversation.Enabled = false;
        conversation.Scheduled = false;
        conversation.NextDue = null;
        if (conversation.LeaseRunId is { } previous)
        {
            var run = await db.SynchronizationRuns.FindAsync([previous], token);
            if (run is { State: "Running" })
            {
                run.State = "Canceled";
                run.Completed = clock.GetUtcNow();
            }
        }
        conversation.LeaseRunId = null;
        conversation.LeaseUntil = null;
        conversation.Revision++;
    }
}

public sealed class TeamsGraphAccess(WorkspaceDb db, ITeamsCredentialProtector protector, ITeamsTokenExchange exchange, TimeProvider clock)
{
    public string Protect(GraphCredential credential) => protector.Protect(credential);

    internal async Task<string> TokenAsync(TeamsConnection connection, CancellationToken token)
    {
        if (!connection.Connected) throw new TeamsGraphException("Disconnected");
        if (connection.Kind == TeamsConnectionKind.Demo) return "synthetic";
        if (connection.Kind == TeamsConnectionKind.ResourceSpecific) return (await exchange.ApplicationAsync(token)).AccessToken;
        if (connection.ProtectedCredential is null) throw new TeamsGraphException("ReconnectRequired");
        var credential = protector.Unprotect(connection.ProtectedCredential);
        if (credential.Expires > clock.GetUtcNow().AddMinutes(3)) return credential.AccessToken;
        if (credential.RefreshToken is null) throw new TeamsGraphException("ReconnectRequired");
        var refreshed = await exchange.RefreshAsync(credential.RefreshToken, token);
        connection.ProtectedCredential = protector.Protect(refreshed with { RefreshToken = refreshed.RefreshToken ?? credential.RefreshToken });
        connection.Revision++;
        await db.SaveChangesAsync(token);
        return refreshed.AccessToken;
    }
}