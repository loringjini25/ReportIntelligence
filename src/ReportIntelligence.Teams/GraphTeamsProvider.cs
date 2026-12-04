using System.Globalization;
using System.Runtime.CompilerServices;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ReportIntelligence.Application;

namespace ReportIntelligence.Teams;

public sealed record TeamsGraphFeatures(bool DiscoverChannels = true);

public sealed class GraphTeamsProvider(HttpClient http, TimeProvider clock, TeamsGraphFeatures features) : ITeamsGraph
{
    private static readonly Uri Root = new("https://graph.microsoft.com/");
    private const int MaximumItems = 2000;
    private const int MaximumPages = 100;

    public async Task<IReadOnlyList<TeamsSource>> DiscoverAsync(string token, CancellationToken cancellationToken)
    {
        var chats = await ReadCollectionAsync("/v1.0/me/chats", "?$top=50", token, cancellationToken);
        var sources = chats.Where(x => Text(x, "chatType") is "oneOnOne" or "group")
            .Select(x => new TeamsSource(Text(x, "chatType") == "group" ? TeamsKind.Group : TeamsKind.Chat,
                RequiredId(x), Label(x, "topic", Text(x, "chatType") == "group" ? "Group chat" : "Individual chat"))).ToList();
        foreach (var team in features.DiscoverChannels ? await ReadCollectionAsync("/v1.0/me/joinedTeams", "", token, cancellationToken) : [])
        {
            var teamId = RequiredId(team);
            var channels = await ReadCollectionAsync($"/v1.0/teams/{Segment(teamId)}/channels", "", token, cancellationToken);
            sources.AddRange(channels.Select(x => new TeamsSource(TeamsKind.Channel, RequiredId(x),
                TeamsText.Safe($"{Label(team, "displayName", "Team")} / {Label(x, "displayName", "Channel")}", 170), teamId)));
            if (sources.Count > MaximumItems) throw new TeamsGraphException("DiscoveryLimit");
        }
        return sources.DistinctBy(x => x.Key).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<TeamsBatch> ReadAsync(TeamsSource source, string token, DateTimeOffset historyStart,
        DateTimeOffset? checkpoint, CancellationToken cancellationToken)
    {
        var started = clock.GetUtcNow();
        var cutoff = checkpoint?.AddMinutes(-10) ?? historyStart;
        if (cutoff < historyStart) cutoff = historyStart;
        var filter = Uri.EscapeDataString("lastModifiedDateTime gt " + cutoff.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        var rootPath = RootPath(source);
        var query = source.Kind == TeamsKind.Channel ? "?$top=50"
            : $"?$top=50&$orderby=lastModifiedDateTime%20desc&$filter={filter}";

        var messages = new List<GraphMessage>();
        await foreach (var entry in ReadPagesAsync(rootPath, query, token, cancellationToken))
        {
            var parsed = Parse(entry);
            if (source.Kind == TeamsKind.Channel && parsed.Deleted is null)
            {
                var rootId = parsed.ExternalId;
                var replies = await ReadCollectionAsync($"{rootPath}/{Segment(rootId)}/replies", "?$top=50",
                    token, cancellationToken);
                var parsedReplies = replies.Select(x => (Entry: x, Message: Parse(x, rootId))).ToArray();
                // Channel threads are ordered by their most recent root or reply update, not by the root's timestamp.
                if (parsed.Modified < cutoff && parsedReplies.All(x => x.Message.Modified < cutoff)) break;
                if (parsed.Created >= historyStart)
                    messages.Add(await AttachHostedAsync(source, entry, parsed, token, cancellationToken));
                foreach (var (replyEntry, reply) in parsedReplies.Where(x => x.Message.Modified >= cutoff))
                    messages.Add(await AttachHostedAsync(source, replyEntry, reply, token, cancellationToken));
            }
            else if (parsed.Modified >= cutoff)
                messages.Add(await AttachHostedAsync(source, entry, parsed, token, cancellationToken));

            if (messages.Count > MaximumItems) throw new TeamsGraphException("MessageLimit");
        }
        return new(messages.DistinctBy(x => x.Key).OrderBy(x => x.Created).ThenBy(x => x.ParentId is not null).ToArray(), started);
    }

    public async Task ProbeAsync(TeamsSource source, string token, CancellationToken cancellationToken)
    {
        using var _ = await GetAsync(new Uri(Root, RootPath(source) + "?$top=1"), token, cancellationToken);
    }

    public async Task<TeamsImage?> HostedImageAsync(TeamsSource source, string token, string message, string? parent,
        string hostedId, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri(Root, $"{MessagePath(source, message, parent)}/hostedContents/{Segment(hostedId)}/$value"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var type = response.Content.Headers.ContentType?.MediaType;
        if (!response.IsSuccessStatusCode || type is not ("image/png" or "image/jpeg")) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var bytes = new byte[512 * 1024 + 1];
        var size = await stream.ReadAtLeastAsync(bytes.AsMemory(), bytes.Length, false, cancellationToken);
        if (size > 512 * 1024 || !HasImageSignature(bytes.AsSpan(0, size), type)) return null;
        return new(bytes[..size], type);
    }

    private static bool HasImageSignature(ReadOnlySpan<byte> bytes, string type) =>
        type == "image/png" ? bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            : bytes.StartsWith(new byte[] { 255, 216, 255 });

    private async Task<GraphMessage> AttachHostedAsync(TeamsSource source, JsonElement entry, GraphMessage message,
        string token, CancellationToken cancellationToken)
    {
        if (message.Deleted is not null || !entry.TryGetProperty("body", out var body)
            || Text(body, "content")?.Contains("hostedContents", StringComparison.OrdinalIgnoreCase) != true) return message;
        var path = $"{MessagePath(source, message.ExternalId, message.ParentId)}/hostedContents";
        try
        {
            var hosted = await ReadCollectionAsync(path, "", token, cancellationToken);
            return message with { Attachments = message.Attachments.Concat(hosted.Take(6)
                .Select(x => new GraphAttachment(RequiredId(x), "Inline image", "Graph hosted content", true))).Take(13).ToArray() };
        }
        catch (TeamsGraphException error) when (error.Message is "Graph403" or "Graph404")
        {
            return message with { Attachments = message.Attachments.Append(new GraphAttachment("inline", "Inline content unavailable", "Graph hosted content")).ToArray() };
        }
    }

    private static string RootPath(TeamsSource source) => source.Kind == TeamsKind.Channel
        ? $"/v1.0/teams/{Segment(source.TeamId!)}/channels/{Segment(source.ExternalId)}/messages"
        : $"/v1.0/chats/{Segment(source.ExternalId)}/messages";

    private static string MessagePath(TeamsSource source, string message, string? parent) =>
        source.Kind == TeamsKind.Channel && parent is not null
            ? $"{RootPath(source)}/{Segment(parent)}/replies/{Segment(message)}" : $"{RootPath(source)}/{Segment(message)}";

    private async Task<List<JsonElement>> ReadCollectionAsync(string path, string query, string token, CancellationToken cancellationToken)
    {
        var items = new List<JsonElement>();
        await foreach (var item in ReadPagesAsync(path, query, token, cancellationToken)) items.Add(item);
        return items;
    }

    private async IAsyncEnumerable<JsonElement> ReadPagesAsync(string path, string query, string token,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Uri? next = new(Root, path + query);
        var expectedPath = Segments(next);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var count = 0;
        while (next is not null)
        {
            if (next.Scheme != "https" || !next.IsDefaultPort || next.UserInfo.Length != 0 || next.Fragment.Length != 0
                || !next.Host.Equals(Root.Host, StringComparison.OrdinalIgnoreCase)
                || !Segments(next).SequenceEqual(expectedPath, StringComparer.Ordinal)
                || !seen.Add(next.AbsoluteUri) || seen.Count > MaximumPages)
                throw new TeamsGraphException("InvalidOrExcessivePagination");

            using var page = await GetAsync(next, token, cancellationToken);
            foreach (var item in page.RootElement.GetProperty("value").EnumerateArray())
            {
                if (++count > MaximumItems) throw new TeamsGraphException("CollectionLimit");
                yield return item.Clone();
            }
            var link = Text(page.RootElement, "@odata.nextLink");
            next = link is null ? null : Uri.TryCreate(link, UriKind.Absolute, out var parsed)
                ? parsed : throw new TeamsGraphException("InvalidPagination");
        }
    }

    private async Task<JsonDocument> GetAsync(Uri address, string token, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                const int maximumBytes = 2 * 1024 * 1024;
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                var buffer = new byte[maximumBytes + 1];
                var size = await stream.ReadAtLeastAsync(buffer.AsMemory(), buffer.Length, false, cancellationToken);
                if (size > maximumBytes) throw new TeamsGraphException("ResponseLimit");
                return JsonDocument.Parse(buffer.AsMemory(0, size));
            }

            var retryable = response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout or HttpStatusCode.RequestTimeout;
            if (!retryable) throw new TeamsGraphException($"Graph{(int)response.StatusCode}");
            var header = response.Headers.RetryAfter;
            var delay = header?.Delta ?? (header?.Date is { } date ? date - clock.GetUtcNow() : TimeSpan.FromSeconds(1 << attempt));
            if (delay > TimeSpan.FromSeconds(60) || attempt == 3)
                throw new TeamsGraphException($"Graph{(int)response.StatusCode}RetryLater", delay);
            await Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, clock, cancellationToken);
        }
    }

    private static GraphMessage Parse(JsonElement item, string? parent = null)
    {
        var created = Date(item, "createdDateTime") ?? throw new TeamsGraphException("MissingCreatedDate");
        var deleted = Date(item, "deletedDateTime");
        var from = item.TryGetProperty("from", out var sender) && sender.ValueKind == JsonValueKind.Object
            ? sender.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.Object)
                .Select(x => Text(x.Value, "displayName")).FirstOrDefault(x => x is not null) : null;
        var body = item.TryGetProperty("body", out var b) ? Text(b, "content") : null;
        var attachments = deleted is null && item.TryGetProperty("attachments", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Take(12).Select(a => new GraphAttachment(
                TeamsText.Safe(Text(a, "id"), 150), TeamsText.Safe(Text(a, "name") ?? "Attachment", 150),
                TeamsText.Safe(Text(a, "contentType") ?? "unknown", 100))).ToList() : [];
        var modified = Date(item, "lastModifiedDateTime") ?? Date(item, "lastEditedDateTime") ?? created;
        if (deleted is { } removed && removed > modified) modified = removed;
        return new(RequiredId(item), parent ?? Text(item, "replyToId"), TeamsText.Safe(from ?? "Unknown author", 120),
            created, modified, deleted, deleted is null ? TeamsText.Safe(body, 1200) : "",
            TeamsText.SourceUrl(Text(item, "webUrl")), attachments);
    }

    private static string Label(JsonElement x, string name, string fallback) => TeamsText.Safe(Text(x, name) ?? fallback, 170);
    private static string RequiredId(JsonElement x) => Text(x, "id") is { Length: > 0 and <= 240 } id
        ? id : throw new TeamsGraphException("InvalidGraphId");
    private static string? Text(JsonElement x, string name) =>
        x.ValueKind == JsonValueKind.Object && x.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static DateTimeOffset? Date(JsonElement x, string name) =>
        DateTimeOffset.TryParse(Text(x, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value) ? value : null;
    private static IEnumerable<string> Segments(Uri address) => address.AbsolutePath.Split('/').Select(Uri.UnescapeDataString);
    private static string Segment(string id) => id is { Length: > 0 and <= 240 } && id is not "." and not ".."
        && !id.Contains('/') && !id.Contains('\\') ? Uri.EscapeDataString(id) : throw new TeamsGraphException("InvalidGraphId");
}