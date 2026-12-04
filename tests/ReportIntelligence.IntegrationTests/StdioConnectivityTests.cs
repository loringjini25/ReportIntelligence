using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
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
    public async Task ProcessBridgeProxiesCatalogAndTeamsReadToolsOverRealLoopback()
    {
        using var host = new LoopbackHost();
        host.UseKestrel(0);
        using var http = host.CreateClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var client = await McpClient.CreateAsync(Transport(http.BaseAddress!.Port, Token),
            cancellationToken: timeout.Token);
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.Equal(ReportIntelligence.Core.ReadOnlyToolNames.All.Order(StringComparer.Ordinal),
            tools.Select(x => x.Name).Order(StringComparer.Ordinal));
        Assert.All(tools, tool => Assert.True(tool.ProtocolTool.Annotations?.ReadOnlyHint));

        Assert.Contains("Synthetic demo", await CallAsync("get_system_status"));
        Assert.Contains("weekly-revenue", await CallAsync("get_report_catalog"));
        Assert.Contains("DepartmentGroup", await CallAsync("get_report_definition", "department-totals"));
        Assert.Contains("RI-103", await CallAsync("get_change_requests"));
        Assert.Contains("DepartmentGroup", await CallAsync("get_investigation_results", "RI-103"));
        Assert.Contains("\"items\":[]", await CallAsync("get_teams_conversations"));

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
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var ready = await http.GetAsync("/api/v1/status", timeout.Token);
        ready.EnsureSuccessStatusCode();

        var credential = sendWrongToken ? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) : null;
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(BridgePath);
        start.ArgumentList.Add("--environment-token");
        start.Environment["REPORTINTELLIGENCE_MCP_PORT"] = http.BaseAddress!.Port.ToString(CultureInfo.InvariantCulture);
        start.Environment.Remove("Workspace__DemoToken");
        if (credential is not null) start.Environment["Workspace__DemoToken"] = credential;

        using var process = Process.Start(start)!;
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            Assert.Equal(sendWrongToken ? 3 : 2, process.ExitCode);
            Assert.Empty(await stdout);
            Assert.DoesNotContain(credential ?? Token, await stderr);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    private static string BridgePath => Path.Combine(AppContext.BaseDirectory, "Bridge", "ReportIntelligence.McpStdio.dll");

    private static StdioClientTransport Transport(int port, string token)
    {
        var env = StdioClientTransportOptions.GetDefaultEnvironmentVariables();
        env["REPORTINTELLIGENCE_MCP_PORT"] = port.ToString(CultureInfo.InvariantCulture);
        env["Workspace__DemoToken"] = token;

        return new(new()
        {
            Command = "dotnet",
            Arguments = [BridgePath, "--environment-token"],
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