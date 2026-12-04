using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Hosting;
using ModelContextProtocol.Client;
using ReportIntelligence.Application;
using ReportIntelligence.Core;
using ReportIntelligence.Data;
using ReportIntelligence.Worker;
using Xunit;

namespace ReportIntelligence.IntegrationTests;

public sealed class TeamsWorkflowTests
{
    private static readonly string Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    [Fact]
    public async Task SyntheticTeamsFlowsFromExplicitSelectionThroughInboxApiAndMcp()
    {
        using var host = new DemoHost();
        using var http = Client(host);
        Assert.Empty((await PageJson(http, "/api/v1/teams/conversations")).GetProperty("items").EnumerateArray());
        await Post(http, "/teams/connect", await FormToken(http), ("kind", "demo"));
        var monitor = await http.GetStringAsync("/teams");
        var account = Regex.Match(monitor, "discover=([0-9a-f-]{36})").Groups[1].Value;
        Assert.True(Guid.TryParse(account, out _));
        var discovered = await http.GetStringAsync("/teams?discover=" + account);
        Assert.Contains("Weekly revenue reporting", discovered);
        Assert.Empty((await PageJson(http, "/api/v1/teams/conversations")).GetProperty("items").EnumerateArray());
        foreach (var source in new[] { "Chat//weekly-demo", "Channel/demo-team/reservations-demo", "Group//department-demo" })
            await Post(http, "/teams/select", await FormToken(http), ("account", account), ("source", source), ("history", "30"), ("minutes", "15"));

        var conversations = (await PageJson(http, "/api/v1/teams/conversations")).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(3, conversations.Length);
        foreach (var item in conversations)
        {
            Assert.False(item.GetProperty("scheduled").GetBoolean());
            await Post(http, $"/teams/{item.GetProperty("id").GetGuid()}/sync", await FormToken(http));
        }

        var inbox = await http.GetStringAsync("/teams/inbox");
        Assert.Contains("DaxIssue", inbox);
        Assert.Contains("Conflicting effective dates", inbox);
        var requests = (await PageJson(http, "/api/v1/teams/requests")).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(3, requests.Length);
        Assert.Equal(new[] { "PBIP", "PBIX", "RDL" }, requests.Select(x => x.GetProperty("format").GetString()).Order());
        var selected = requests.Single(x => x.GetProperty("reportId").GetString() == "reservations");
        var requestId = selected.GetProperty("id").GetString()!;
        var related = (await PageJson(http, $"/api/v1/teams/requests/{requestId}/messages")).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(3, related.Length);
        Assert.Equal("200", related[1].GetProperty("replyTo").GetString());
        var conv = selected.GetProperty("conversationId").GetGuid();

        for (var run = 0; run < 2; run++)
            await Post(http, $"/teams/{conv}/sync", await FormToken(http));
        Assert.Equal(3, (await PageJson(http, $"/api/v1/teams/requests/{requestId}/messages")).GetProperty("items").GetArrayLength());
        Assert.Equal(3, (await PageJson(http, "/api/v1/teams/requests")).GetProperty("items").GetArrayLength());
        Assert.All((await PageJson(http, $"/api/v1/teams/runs?conversation={conv}")).GetProperty("items").EnumerateArray(),
            x => Assert.Equal("Succeeded", x.GetProperty("state").GetString()));

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var transport = new HttpClientTransport(new() { Endpoint = new Uri(http.BaseAddress!, "mcp"),
            TransportMode = HttpTransportMode.StreamableHttp }, http);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        var result = await client.CallToolAsync("get_request_clarifications",
            new Dictionary<string, object?> { ["requestId"] = requestId }, cancellationToken: timeout.Token);
        Assert.NotEqual(true, result.IsError);
        Assert.Contains(result.StructuredContent!.Value.GetProperty("items").EnumerateArray(), x => x.GetProperty("conflict").GetBoolean());
        Assert.Contains("2026-11-15", result.StructuredContent.Value.GetRawText());
        var cases = new (string Tool, Dictionary<string, object?> Arguments, string Expected)[]
        {
            ("get_teams_conversations", new(), "Reservations policy"),
            ("get_teams_messages", new() { ["conversationId"] = conv }, "Clarification"),
            ("get_conversation_context", new() { ["conversationId"] = conv }, "Reservations policy"),
            ("search_teams_messages", new() { ["text"] = "effective date", ["conversationId"] = conv }, "2026-11-15"),
            ("get_message_details", new() { ["messageId"] = related[1].GetProperty("id").GetGuid() }, "2026-11-01"),
            ("get_request_messages", new() { ["requestId"] = requestId }, "2026-11-15"),
            ("get_requests_by_report", new() { ["reportId"] = "reservations" }, requestId),
            ("get_teams_sync_status", new() { ["conversationId"] = conv }, "Succeeded")
        };
        foreach (var (tool, arguments, expected) in cases)
        {
            var call = await client.CallToolAsync(tool, arguments, cancellationToken: timeout.Token);
            Assert.NotEqual(true, call.IsError);
            Assert.Contains(expected, call.StructuredContent!.Value.GetRawText());
        }

        var version = selected.GetProperty("version").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var unresolved = await http.PostAsync($"/teams/request/{requestId}", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["version"] = version, ["action"] = "Confirm", ["__RequestVerificationToken"] = await FormToken(http)
        }));
        Assert.Equal(HttpStatusCode.Conflict, unresolved.StatusCode);
        await Post(http, $"/teams/request/{requestId}", await FormToken(http),
            ("version", version), ("action", "Confirm"), ("effectiveDate", "2026-11-15"));
        var confirmed = await PageJson(http, $"/api/v1/teams/requests/{requestId}");
        Assert.Equal("Confirmed", confirmed.GetProperty("status").GetString());
        Assert.Equal("2026-11-15", confirmed.GetProperty("resolvedEffectiveDate").GetString());
    }

    [Fact]
    public async Task SchedulerUsesDueSelectionsAndReusesCheckpointAfterEditsDeletionAndPurge()
    {
        var clock = new ManualClock();
        var graph = new RevisionGraph(clock);
        using var host = new DemoHost(clock, graph);
        using var http = Client(host);
        await using var scope = host.Services.CreateAsyncScope();
        var admin = scope.ServiceProvider.GetRequiredService<TeamsAdministration>();
        var read = scope.ServiceProvider.GetRequiredService<ITeamsRead>();
        await admin.ConnectAsync(TeamsConnectionKind.Demo, "Fixture account", null, default);
        var account = Assert.Single(await admin.AccountsAsync(default)).Id;
        Assert.False(await admin.SelectAsync(account, "Chat//not-discovered", 30, 15, true, default));
        Assert.True(await admin.SelectAsync(account, RevisionGraph.Source.Key, 30, 15, true, default));
        var item = Assert.Single((await read.ConversationsAsync(0, 10, default)).Items);
        var worker = new TeamsSyncWorker(host.Services.GetRequiredService<IServiceScopeFactory>(), clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TeamsSyncWorker>.Instance);
        await worker.RunDueAsync(default);
        Assert.Empty(graph.Checkpoints);
        clock.Advance(15);
        await worker.RunDueAsync(default);
        clock.Advance(15);
        await worker.RunDueAsync(default);
        clock.Advance(15);
        await worker.RunDueAsync(default);

        Assert.Equal(3, graph.Checkpoints.Count);
        Assert.Null(graph.Checkpoints[0]);
        Assert.NotNull(graph.Checkpoints[1]);
        Assert.True(graph.Checkpoints[2] > graph.Checkpoints[1]);
        var message = Assert.Single((await read.MessagesAsync(item.Id, new(), 0, 10, default)).Items);
        var detail = await read.MessageAsync(message.Id, default);
        Assert.True(detail!.Message.Deleted);
        Assert.Equal(3, detail.Versions.Count);
        Assert.Empty(detail.Attachments);
        var request = Assert.Single((await read.RequestsAsync(null, 0, 10, default)).Items);
        Assert.True(request.InvestigationOutdated);
        await using var cleanup = host.Services.CreateAsyncScope();
        var currentAdmin = cleanup.ServiceProvider.GetRequiredService<TeamsAdministration>();
        Assert.True(await currentAdmin.DisableAsync(item.Id, default));
        Assert.True(await currentAdmin.PurgeAsync(item.Id, default));
        Assert.Null(await read.MessageAsync(message.Id, default));
        Assert.Empty((await read.RequestsAsync(null, 0, 10, default)).Items);
        Assert.Empty((await read.RunsAsync(item.Id, 0, 10, default)).Items);
    }

    [Fact]
    public async Task RetryAfterSurvivesTheRequestAndCompetingSynchronizationIsBusy()
    {
        var clock = new ManualClock();
        var graph = new ThrottleGraph(clock);
        using var host = new DemoHost(clock, graph);
        using var http = Client(host);
        await using var setup = host.Services.CreateAsyncScope();
        var admin = setup.ServiceProvider.GetRequiredService<TeamsAdministration>();
        await admin.ConnectAsync(TeamsConnectionKind.Demo, "Fixture account", null, default);
        var account = Assert.Single(await admin.AccountsAsync(default)).Id;
        Assert.True(await admin.SelectAsync(account, RevisionGraph.Source.Key, 30, 15, false, default));
        var id = Assert.Single((await setup.ServiceProvider.GetRequiredService<ITeamsRead>()
            .ConversationsAsync(0, 10, default)).Items).Id;
        async Task<TeamsSyncResult> Run()
        {
            await using var scope = host.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<TeamsSync>().ManualAsync(id, default);
        }
        Assert.Equal("Graph429RetryLater", (await Run()).Error);
        Assert.Equal("Throttled", (await Run()).State);
        Assert.Equal(1, graph.Calls);
        clock.Advance(20);
        var pending = Run();
        await graph.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try { Assert.Equal("Busy", (await Run()).State); }
        finally { graph.Release.TrySetResult(); }
        Assert.Equal("Succeeded", (await pending).State);
    }

    private static HttpClient Client(DemoHost host)
    {
        var http = host.CreateClient(new() { AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        return http;
    }

    private static async Task<string> FormToken(HttpClient http)
    {
        var body = await http.GetStringAsync("/teams");
        var token = Regex.Match(body, """name="__RequestVerificationToken"[^>]+value="([^"]+)" """.TrimEnd()).Groups[1].Value;
        Assert.NotEmpty(token);
        return token;
    }

    private static async Task Post(HttpClient http, string path, string token, params (string Key, string Value)[] fields)
    {
        using var response = await http.PostAsync(path, new FormUrlEncodedContent(fields
            .Append(("__RequestVerificationToken", token)).Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2))));
        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.DoesNotContain("Unavailable", response.Headers.Location?.OriginalString);
    }

    private static Task<JsonElement> PageJson(HttpClient http, string path) => http.GetFromJsonAsync<JsonElement>(path);

    private sealed class DemoHost(TimeProvider? clock = null, ITeamsGraph? graph = null) : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [HostDefaults.EnvironmentKey] = "Testing", ["Workspace:Synthetic"] = "true", ["Workspace:DemoToken"] = Token
            }));
            return base.CreateHost(builder);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.ConfigureServices(services =>
        {
            if (clock is not null) { services.RemoveAll<TimeProvider>(); services.AddSingleton(clock); }
            if (graph is not null) { services.RemoveAll<ITeamsGraph>(); services.AddSingleton(graph); }
        });
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(int minutes) => now = now.AddMinutes(minutes);
    }

    private sealed class ThrottleGraph(ManualClock clock) : ITeamsGraph
    {
        public int Calls { get; private set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<TeamsSource>> DiscoverAsync(string token, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TeamsSource>>([RevisionGraph.Source]);

        public async Task<TeamsBatch> ReadAsync(TeamsSource source, string token, DateTimeOffset historyStart, DateTimeOffset? checkpoint,
            CancellationToken cancellationToken)
        {
            if (++Calls == 1) throw new TeamsGraphException("Graph429RetryLater", TimeSpan.FromMinutes(20));
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return new([], clock.GetUtcNow());
        }
    }

    private sealed class RevisionGraph(ManualClock clock) : ITeamsGraph
    {
        public static TeamsSource Source { get; } = new(TeamsKind.Chat, "edits", "Department totals");
        public List<DateTimeOffset?> Checkpoints { get; } = [];
        public Task<IReadOnlyList<TeamsSource>> DiscoverAsync(string token, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TeamsSource>>([Source]);

        public Task<TeamsBatch> ReadAsync(TeamsSource source, string token, DateTimeOffset historyStart, DateTimeOffset? checkpoint,
            CancellationToken cancellationToken)
        {
            Checkpoints.Add(checkpoint);
            var now = clock.GetUtcNow();
            var stage = Checkpoints.Count;
            return Task.FromResult(new TeamsBatch(
                [new("f1", null, "Synthetic user", now.Date, now, stage == 3 ? now : null,
                    stage == 1 ? "Department totals are incorrect" : "Department totals are incorrect with a filter", null,
                    [new("f", "Synthetic screenshot", "image/png")])], now));
        }
    }
}