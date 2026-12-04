# Read-only MCP and API

The ASP.NET Core host serves Streamable HTTP at /mcp. Run the local demo from a shell with a random, per-session credential. For PowerShell:

```powershell
$env:Workspace__DemoToken = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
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

The official C# MCP SDK client exercises authenticated discovery and calls in the integration suite. The local demo token is intended for local clients. ChatGPT plugins support Streamable HTTP and OAuth subject to workspace controls and network reachability. To complete the ChatGPT acceptance test, provision the restricted OAuth integration, verify discovery and tenant role enforcement, and connect the deployed endpoint or an approved Secure MCP Tunnel from the target workspace. Keep the loopback demo private.

- [ChatGPT custom MCP server guide](https://developers.openai.com/api/docs/guides/custom-mcp-server)
- [OpenAI plugin authentication](https://developers.openai.com/plugins/build/auth)
- [Official C# SDK](https://csharp.sdk.modelcontextprotocol.io/)