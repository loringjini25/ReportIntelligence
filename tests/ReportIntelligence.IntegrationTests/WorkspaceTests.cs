using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using ModelContextProtocol.Client;
using Xunit;

namespace ReportIntelligence.IntegrationTests;

public sealed class WorkspaceTests
{
    private static readonly string Token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    [Fact]
    public async Task DashboardLinksReportEvidenceAndShowsARealCodeComparison()
    {
        using var host = Host();
        using var client = host.CreateClient();
        var index = await client.GetStringAsync("/");
        Assert.Contains("Reporting workspace", index);
        Assert.Contains("Weekly revenue shows a full-year comparison", index);
        Assert.Contains("Needs clarification", index);
        var report = await client.GetStringAsync("/reports/department-totals");
        Assert.Contains("DepartmentGroup", report);
        Assert.Contains("DepartmentSales", report);
        var investigation = await client.GetStringAsync("/requests/RI-103");
        Assert.Contains("Code comparison", investigation);
        Assert.Contains("DepartmentGroup", investigation);
    }

    [Fact]
    public async Task BrowserReviewPersistsOnlyAnInternalDecisionAndRejectsAnOldVersion()
    {
        using var host = Host();
        using var client = host.CreateClient(new() { AllowAutoRedirect = false });
        var before = await client.GetStringAsync("/reports/department-totals");
        var investigation = await client.GetStringAsync("/requests/RI-103");
        var requestToken = Regex.Match(investigation, """name="__RequestVerificationToken"[^>]+value="([^"]+)" """.TrimEnd())
            .Groups[1].Value;
        Assert.NotEmpty(requestToken);
        HttpContent Form() => new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["decision"] = "Approve", ["version"] = "0", ["__RequestVerificationToken"] = requestToken
        });

        using var approved = await client.PostAsync("/requests/RI-103/review", Form());
        Assert.Equal(HttpStatusCode.Found, approved.StatusCode);
        using var stale = await client.PostAsync("/requests/RI-103/review", Form());
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var reviewed = await client.GetStringAsync("/requests/RI-103");
        Assert.Contains("Local demo reviewer", reviewed);
        Assert.Contains("Approved", reviewed);
        Assert.Equal(before, await client.GetStringAsync("/reports/department-totals"));
    }

    [Fact]
    public async Task ReadApiPaginatesReportsAndReturnsNotFoundForUnknownIds()
    {
        using var host = Host();
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        var page = await client.GetFromJsonAsync<JsonElement>("/api/v1/reports?limit=1");
        Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(1, page.GetProperty("nextOffset").GetInt32());
        var next = await client.GetFromJsonAsync<JsonElement>("/api/v1/reports?offset=1&limit=99");
        Assert.Equal(2, next.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, next.GetProperty("nextOffset").ValueKind);
        using var unknown = await client.GetAsync("/api/v1/reports/missing");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task OfficialMcpClientDiscoversOnlyFiveReadToolsAndReceivesStructuredEvidence()
    {
        using var host = Host();
        using var http = host.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        var transport = new HttpClientTransport(new()
        {
            Endpoint = new Uri(http.BaseAddress!, "mcp"),
            TransportMode = HttpTransportMode.StreamableHttp
        }, http);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.Equal(new[]
        {
            "get_change_requests", "get_investigation_results", "get_report_catalog",
            "get_report_definition", "get_system_status"
        }, tools.Select(x => x.Name).Order(StringComparer.Ordinal));
        Assert.All(tools, tool =>
        {
            Assert.True(tool.ProtocolTool.Annotations?.ReadOnlyHint);
            Assert.False(tool.ProtocolTool.Annotations?.DestructiveHint);
        });
        var result = await client.CallToolAsync("get_report_definition",
            new Dictionary<string, object?> { ["id"] = "department-totals" }, cancellationToken: timeout.Token);
        Assert.NotEqual(true, result.IsError);
        Assert.Contains("DepartmentGroup", result.StructuredContent!.Value.GetRawText());
        Assert.Equal("RDL", result.StructuredContent.Value.GetProperty("report").GetProperty("format").GetString());
        var page = await client.CallToolAsync("get_report_catalog",
            new Dictionary<string, object?> { ["limit"] = 1 }, cancellationToken: timeout.Token);
        Assert.Equal(1, page.StructuredContent!.Value.GetProperty("nextOffset").GetInt32());
        var rejected = await client.CallToolAsync("get_report_definition",
            new Dictionary<string, object?> { ["id"] = "../private" }, cancellationToken: timeout.Token);
        Assert.True(rejected.IsError);
    }

    private static TestHost Host() => new(Token);

    private sealed class TestHost(string token) : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    [HostDefaults.EnvironmentKey] = "Testing",
                    ["Workspace:Synthetic"] = "true",
                    ["Workspace:DemoToken"] = token
                }));
            return base.CreateHost(builder);
        }
    }
}