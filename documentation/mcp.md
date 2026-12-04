# Read-only MCP and API

The ASP.NET Core host serves Streamable HTTP at /mcp. Run the local demo from a shell with a random, per-session credential. For PowerShell:

```powershell
$bytes = New-Object byte[] 32
$rng = [Security.Cryptography.RandomNumberGenerator]::Create()
try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
$env:Workspace__DemoToken = [Convert]::ToBase64String($bytes)
dotnet run --project src/ReportIntelligence.Web --launch-profile 'Local demo'
```

In your local MCP client, configure Streamable HTTP, the endpoint http://127.0.0.1:5074/mcp, and the Authorization header with Bearer followed by the generated token. Pass it through the client's local secret configuration. The same credential grants read access to /api/v1/status, /api/v1/reports, /api/v1/reports/{id}, /api/v1/requests, /api/v1/requests/{id}, and /openapi/v1.json. Use the catalog and request tool offsets for pagination. Page size is capped at 20. The service applies endpoint authorization, a shared rate limit, bounded responses, and MCP tool audit logs with tool name, actor and request trace ID.

| Tool | Result |
| --- | --- |
| get_system_status | Workspace mode, read access and supported report formats |
| get_report_catalog | Paged report catalog |
| get_report_definition | A report's static evidence and inspection limits |
| get_change_requests | Requests ordered by priority |
| get_investigation_results | A saved investigation, proposal, validation notes, and review history |

## ChatGPT connection status

The official C# MCP SDK client exercises authenticated discovery and calls in the integration suite. The local demo token is intended for local clients. ChatGPT plugins support Streamable HTTP and OAuth subject to workspace controls and network reachability. For a remote staging test, set Mcp__ResourceUrl to the exact HTTPS endpoint ending in /mcp. Configure an Entra delegated scope named mcp.read on the API registration with Application ID URI api://<API client ID>. The MCP endpoint publishes Protected Resource Metadata and requires a signed API access token with both this delegated scope and the Reports.Read or Reports.Review role. Discovery and role, scope, and audience validation are covered with locally signed fixture tokens. Complete the acceptance test in the target ChatGPT workspace with an approved OAuth client registration and a reachable endpoint or approved Secure MCP Tunnel. Validate the identity provider metadata and token exchange before permitting organizational data. Keep the loopback demo private.

- [ChatGPT custom MCP server guide](https://developers.openai.com/api/docs/guides/custom-mcp-server)
- [OpenAI plugin authentication](https://developers.openai.com/plugins/build/auth)
- [Official C# SDK](https://csharp.sdk.modelcontextprotocol.io/)