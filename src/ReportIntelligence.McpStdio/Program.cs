using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

string[] readTools =
[
    "get_system_status", "get_report_catalog", "get_report_definition",
    "get_change_requests", "get_investigation_results"
];

if (args.Length > 1 || args.Length == 1 && args[0] != "--environment-token")
{
    Console.Error.WriteLine("Usage: ReportIntelligence.McpStdio [--environment-token]");
    return 2;
}

var portText = Environment.GetEnvironmentVariable("REPORTINTELLIGENCE_MCP_PORT") ?? "5074";
if (!ushort.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port == 0)
{
    Console.Error.WriteLine("REPORTINTELLIGENCE_MCP_PORT must be a TCP port from 1 to 65535.");
    return 2;
}

string? token;
try
{
    token = LocalCredential.Read(environmentOnly: args.Length == 1);
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
{
    Console.Error.WriteLine("The current Windows user could not open or decrypt the local ReportIntelligence credential.");
    return 2;
}

if (token is not { Length: >= 43 and <= 512 } || token.Any(x => x <= ' ' || x >= '\u007f'))
{
    Console.Error.WriteLine("Set Workspace__DemoToken or provision the current-user Windows desktop credential.");
    return 2;
}

// The STDIO peer receives only read tools. Each upstream call is authenticated against the loopback host.
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
var transport = new HttpClientTransport(new()
{
    Endpoint = new Uri($"http://127.0.0.1:{port}/mcp"),
    TransportMode = HttpTransportMode.StreamableHttp
}, http);
using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(8));

try
{
    await using var upstream = await McpClient.CreateAsync(transport, cancellationToken: startup.Token);
    var available = (await upstream.ListToolsAsync(cancellationToken: startup.Token))
        .Select(tool => tool.ProtocolTool)
        .Where(tool => readTools.Contains(tool.Name, StringComparer.Ordinal)
            && tool.Annotations is { ReadOnlyHint: true, DestructiveHint: false, OpenWorldHint: false })
        .ToArray();

    if (available.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() != readTools.Length
        || available.Length != readTools.Length)
    {
        Console.Error.WriteLine("The loopback MCP server did not advertise the five expected read-only tools.");
        return 3;
    }

    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
    builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
    builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Services.AddMcpServer()
        .WithStdioServerTransport()
        .WithListToolsHandler((_, _) => ValueTask.FromResult(new ListToolsResult { Tools = available }))
        .WithCallToolHandler(async (request, cancellationToken) =>
        {
            if (request.Params is not { } parameters || !readTools.Contains(parameters.Name, StringComparer.Ordinal))
            {
                throw new McpProtocolException("Unknown read tool.", McpErrorCode.InvalidParams);
            }

            return await upstream.CallToolAsync(new CallToolRequestParams
            {
                Name = parameters.Name,
                Arguments = parameters.Arguments
            }, cancellationToken);
        });
    await builder.Build().RunAsync();
    return 0;
}
catch (Exception error) when (error is HttpRequestException or McpException or OperationCanceledException)
{
    Console.Error.WriteLine("Could not connect to the authenticated ReportIntelligence MCP endpoint on loopback. Check the demo port and credential.");
    return 3;
}