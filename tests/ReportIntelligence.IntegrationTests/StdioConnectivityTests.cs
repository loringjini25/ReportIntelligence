using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Client;
using Xunit;

namespace ReportIntelligence.IntegrationTests;

public sealed class StdioConnectivityTests
{
    private static readonly string Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    [Fact]
    public async Task ProcessBridgeProxiesAllFiveReadToolsOverRealLoopback()
    {
        using var host = new LoopbackHost();
        host.UseKestrel(0);
        using var http = host.CreateClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var client = await McpClient.CreateAsync(Transport(http.BaseAddress!.Port, Token),
            cancellationToken: timeout.Token);
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.Equal(new[]
        {
            "get_change_requests", "get_investigation_results", "get_report_catalog",
            "get_report_definition", "get_system_status"
        }, tools.Select(x => x.Name).Order(StringComparer.Ordinal));
        Assert.All(tools, tool => Assert.True(tool.ProtocolTool.Annotations?.ReadOnlyHint));

        Assert.Contains("Synthetic demo", await CallAsync("get_system_status"));
        Assert.Contains("weekly-revenue", await CallAsync("get_report_catalog"));
        Assert.Contains("DepartmentGroup", await CallAsync("get_report_definition", "department-totals"));
        Assert.Contains("RI-103", await CallAsync("get_change_requests"));
        Assert.Contains("DepartmentGroup", await CallAsync("get_investigation_results", "RI-103"));

        async Task<string> CallAsync(string name, string? id = null)
        {
            var result = await client.CallToolAsync(name,
                id is null ? null : new Dictionary<string, object?> { ["id"] = id },
                cancellationToken: timeout.Token);
            Assert.NotEqual(true, result.IsError);
            return result.StructuredContent!.Value.GetRawText();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessBridgeRejectsMissingAndInvalidCredentials(bool sendWrongToken)
    {
        using var host = new LoopbackHost();
        host.UseKestrel(0);
        using var http = host.CreateClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var credential = sendWrongToken ? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) : null;
        var error = await Assert.ThrowsAsync<ClientTransportClosedException>(async () =>
        {
            await using var _ = await McpClient.CreateAsync(Transport(http.BaseAddress!.Port, credential),
                cancellationToken: timeout.Token);
        });
        Assert.Contains(sendWrongToken ? "exit code: 3" : "exit code: 2", error.Message);
        Assert.DoesNotContain(credential ?? Token, error.Message);
    }

    private static StdioClientTransport Transport(int port, string? token)
    {
        var env = StdioClientTransportOptions.GetDefaultEnvironmentVariables();
        env.Remove("Workspace__DemoToken");
        env["REPORTINTELLIGENCE_MCP_PORT"] = port.ToString(CultureInfo.InvariantCulture);
        if (token is not null)
        {
            env["Workspace__DemoToken"] = token;
        }

        return new(new()
        {
            Command = "dotnet",
            Arguments = [Path.Combine(AppContext.BaseDirectory, "Bridge", "ReportIntelligence.McpStdio.dll"), "--environment-token"],
            InheritEnvironmentVariables = false,
            EnvironmentVariables = env
        });
    }

    private sealed class LoopbackHost : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    [HostDefaults.EnvironmentKey] = "Testing",
                    ["Workspace:Synthetic"] = "true",
                    ["Workspace:DemoToken"] = Token
                }));
            return base.CreateHost(builder);
        }
    }
}