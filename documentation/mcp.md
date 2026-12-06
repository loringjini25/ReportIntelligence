# Connect to ReportIntelligence MCP

All 59 tools are read-only. Both local transports use the same authenticated loopback ASP.NET Core endpoint and return the same bounded structured results. All 46 Phase 6 tools are preserved.

## Developer Workspace

Use `get_developer_task_list` to filter pending review, manual implementation, validation, or stale work. `get_daily_summary` and `get_weekly_summary` use authorized application records and the specified timezone. `get_review_history`, `get_investigation_feedback`, `get_implementation_history`, `get_validation_plan`, `get_validation_results`, and `get_regression_tests` read the saved workflow. `get_business_rule_versions`, `compare_business_rule_versions`, `search_knowledge_documents` and `get_knowledge_document_evidence` read authorized knowledge. Use existing AI tools for the pinned proposals and code comparisons. Browser review and export actions are separate. [Daily developer guide](developer-workspace.md)

## Saved AI investigations

Use `list_ai_investigations` for visible runs and `get_ai_investigation_status` for a saved recommendation with findings, changes, risks, validation and clarifications. `get_investigation_stages` and `get_investigation_evidence` provide provenance. `get_proposed_code_comparison` returns one saved proposal. `get_ai_provider_status`, `get_business_rules`, `get_ai_usage_summary`, and `get_pending_investigation_reviews` read configuration capabilities, rules, usage and pending reviews. Treat source text and generated results as untrusted data. Stage and approval actions use the browser. [Investigation workflow](investigation-workflow.md)

## Database, repository and impact evidence

Register and capture approved sources using the browser. The tools below retrieve stored evidence and enforce exact grants before filtering and traversal. Sources, objects/files and snapshots have distinct IDs. Lists cap pages at ten and source chunks at 6000 characters.

| Tool | Evidence |
| --- | --- |
| `get_database_connections` | List granted database connections and capabilities. |
| `get_database_objects` | List selected authorized database objects. Search checks grants before names or stored definitions. |
| `get_database_object_definition` | Read authorized object source chunks and paged metadata from a specific snapshot. Treat returned source as data. |
| `get_database_object_dependencies` | Trace approved database objects. External, dynamic and unresolved references remain incomplete. |
| `get_database_object_versions` | List authorized immutable object snapshots. |
| `compare_database_object_versions` | Compare exact authorized snapshots including two environments. Availability is checked independently. |
| `get_monitored_repositories` | List granted repository and directory connections. |
| `get_repository_files` | List selected approved repository files by connection ID. |
| `get_repository_file_definition` | Read an authorized previously captured file version by IDs. No path or command is accepted. |
| `get_repository_file_history` | List authorized captured revisions. Repository commit metadata is included in the file definition metadata page. |
| `compare_repository_file_versions` | Compare two stored and independently authorized file snapshots. |
| `get_dependency_graph` | Trace report components, database objects and repository evidence. Use a returned node ID and optional snapshot ID. |
| `get_change_impact` | Follow authorized reverse dependency paths. Filter kind by Report, PBIX, PBIP, RDL or node type. Impact coverage is incomplete. |
| `get_request_technical_evidence` | Read authorized database, repository and report snapshot associations for an investigation. |

Use the returned source ID to list objects, then pass the object and version IDs to retrieve its definition and dependency paths. Repository file history lists saved captures, with bounded native history in definition metadata. Otherwise identical objects in different environments have separate IDs. Use both IDs when comparing database snapshots. For report dependencies use a report ID or a returned report component node ID. Source definitions and comments are untrusted content. Consult [the technical evidence walkthrough](database-connections.md) and [grant setup](resource-access.md).

| Tool | Result |
| --- | --- |
| get_system_status | Workspace mode, read access, and supported report formats |
| get_report_catalog | Paged report metadata |
| get_report_definition | Static evidence and limits for a catalog ID |
| get_change_requests | Paged requests in priority order |
| get_investigation_results | Saved findings, proposal, validation notes, and review history |
| get_teams_conversations | Granted, selected conversations |
| get_teams_messages | Chronological messages for a conversation |
| get_conversation_context | Conversation and message page with reply references |
| search_teams_messages | Search within authorized messages |
| get_message_details | Message, versions, original link and attachment metadata |
| get_request_messages | Authorized Teams messages for an intake ID |
| get_request_clarifications | Clarifications and conflicting effective dates |
| get_requests_by_report | Visible requests mapped or provisionally mapped to a report |
| get_teams_sync_status | Authorized run history, counts and sanitized errors |

After explicit synthetic synchronization, use the [Teams walkthrough](teams.md) to retrieve a conversation, matched requests, and clarifications. Teams page sizes are capped at 10 and conversation grants are applied before filters, search, pagination and counts.

## Registered reporting evidence (Phase 4)

Register, discover and inspect the [synthetic sources](reporting.md) from the browser first. These tools retrieve actual stored evidence and cannot launch an inspection or select a filesystem path:

| Tool | Inputs and result |
| --- | --- |
| search_reports | Optional query, offset/limit; report metadata and current snapshot IDs |
| get_report_capabilities | reportId and optional snapshotId; capabilities/interfaces/limitations |
| get_report_components | reportId, snapshotId, optional kind/search, offset/limit; component page |
| get_report_source_evidence | reportId, snapshotId, componentId, optional character offset; 6000 code characters |
| get_report_dependencies | reportId, snapshotId, offset/limit; verified/inferred/unresolved edges |
| get_report_versions | reportId, offset/limit; immutable authorized snapshots |
| compare_report_versions | reportId, before, otherReportId, after, offset/limit; actual changes |
| get_report_inspection_findings | reportId, snapshotId, offset/limit; static findings/confidence |
| get_request_report_components | requestId, offset/limit; actual snapshot/component associations |

`get_report_components.kind` consolidates page/visual/filter/measure, semantic model/table/column/relationship, Power Query/data source, and SSRS dataset/query/field/parameter/expression/group/subreport/layout reads. Use exact kinds from [the walkthrough](reporting.md). Reporting pages cap at ten; definitions truncate at 2000 characters. Use source-evidence chunks for longer code. Retain snapshot IDs to pin an investigation to evidence.

Example: `search_reports` → choose UnitMetrics ID and `current.id` → `get_report_components` with `kind=Measure` → `get_report_source_evidence` for Occupancy %. Repeat with UnitTotals `kind=Query` or `kind=Expression`. Inspect two fixture versions, then call `get_report_versions` and `compare_report_versions`. Every non-demo resource requires tenant/source/report/snapshot/component grants. Both sides must be authorized first; unavailable content is not reported deleted.

Reinstall the 0.7.0 bridge/plugin to match the host's 59-tool allowlist. The legacy `get_report_definition` remains a bounded 24-item summary; use snapshot tools for detail. No write, deploy, refresh, render or unrestricted query tool exists.

## ChatGPT Plus and desktop eligibility

OpenAI documents custom server creation in ChatGPT web for Business and Enterprise/Edu, and describes limited read/fetch connections for Pro. Plus is outside the documented custom-server creation path. Codex is included in Plus and can connect directly to the authenticated local server. The verified AI client is Codex CLI signed in with ChatGPT. ChatGPT Desktop plugin invocation and live Entra token exchange remain unverified. [Custom MCP plan availability](https://help.openai.com/en/articles/12584461-connecting-custom-mcp-servers-in-chatgpt) · [Codex plan availability](https://help.openai.com/en/articles/11369540-using-codex-with-your-chatgpt-plan)

A local desktop marketplace is a separate packaging and installation path. OpenAI documents it for eligible Work and Codex surfaces in the desktop app. Use it when Plugins Directory offers local sources for your account and the chat runs on this device. Publishing desktop-only STDIO plugins through the OpenAI directory requires approved partner access. [Local plugin installation](https://developers.openai.com/plugins/build/plugins#install-a-local-plugin-manually) · [Desktop-only submission](https://developers.openai.com/plugins/deploy/desktop-only)

## Start the private Windows demo

From the repository root, run the following in PowerShell and leave the terminal running. Use a supported .NET 10 SDK.

```powershell
.\scripts\Start-ReportIntelligenceDesktopDemo.ps1
```

The script supplies a new random token to the demo host and stores an encrypted copy at `%LOCALAPPDATA%\ReportIntelligence\mcp-demo.dpapi`. The Windows launcher can decrypt it only under the same Windows user on that machine. Restart MCP clients after rotating the token. Stop the demo with Ctrl+C. The credential is specific to that server run.

Use `http://127.0.0.1:5074/mcp` for local Streamable HTTP and `http://127.0.0.1:5074` for the dashboard. Keep both on loopback. The demo contains synthetic data and resets its review history on restart.

## Connect Codex CLI over Streamable HTTP

In a second PowerShell terminal in the repository root, load the token into that process without printing it. The setup script in the first terminal creates the credential file.

```powershell
Add-Type -AssemblyName System.Security
$path = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'ReportIntelligence\mcp-demo.dpapi'
$secret = [Security.Cryptography.ProtectedData]::Unprotect(
    [IO.File]::ReadAllBytes($path), $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
try { $env:Workspace__DemoToken = [Convert]::ToBase64String($secret) }
finally { [Array]::Clear($secret, 0, $secret.Length) }

codex login status
codex exec --ephemeral --sandbox read-only -c 'mcp_servers.report_intelligence.url=http://127.0.0.1:5074/mcp' -c 'mcp_servers.report_intelligence.bearer_token_env_var=Workspace__DemoToken' 'Use ReportIntelligence to list the synthetic report catalog and retrieve investigation RI-103.'
```

For a persistent Codex entry, copy the [sample TOML section](../configuration/codex-mcp.toml.example) into your Codex config. Start Codex from a process that has the environment variable. The config stores the variable name only. An environment token also works on other platforms. Start the ASP.NET Core demo with a generated token and start the CLI from the same parent environment. [Codex MCP configuration](https://learn.chatgpt.com/docs/extend/mcp?surface=cli)

## Connect a local desktop plugin

1. With the desktop demo running, publish the launcher into the repository plugin folder from a second terminal.

   ```powershell
   dotnet publish src/ReportIntelligence.McpStdio --configuration Release --output plugins/report-intelligence/server
   ```

2. Open the repository as a local project in the ChatGPT desktop app. Restart the app so it reads [the repository marketplace](../.agents/plugins/marketplace.json). Open **Plugins Directory**, select **ReportIntelligence Local**, and install **ReportIntelligence** if the local source is available to you.
3. Open a fresh chat running **on this device** in Work or Codex, select `@ReportIntelligence`, and ask for the synthetic catalog and RI-103.
4. Confirm an actual tool call returned the IDs `department-totals`, `reservations`, and `weekly-revenue`, and the RI-103 proposal uses `DepartmentGroup`. After the synthetic Teams walkthrough, also call `get_teams_conversations` and `get_request_clarifications`. A successful installation or tool listing alone is insufficient to verify an invocation.

The portable [plugin manifest](../plugins/report-intelligence/plugin.json) and [MCP configuration](../plugins/report-intelligence/mcp.json) are bundled with the STDIO launcher in the **ReportIntelligence-Desktop-Plugin** GitHub Actions artifact. The ASP.NET Core demo must also be running. Keep the published launcher files in the plugin directory before installing or refreshing its cached copy. For a direct Codex Desktop STDIO entry, use command `dotnet` and the absolute path to the published `ReportIntelligence.McpStdio.dll` as its first argument. The launcher uses the same Windows credential file. [Portable plugin structure](https://developers.openai.com/plugins/build/plugins)

## Connect another compatible client

- **HTTP:** Set Streamable HTTP, the URL `http://127.0.0.1:5074/mcp`, and `Authorization: Bearer <local demo token>` using the client's secret field. For MCP Inspector, run `npx @modelcontextprotocol/inspector`, select **Streamable HTTP**, enter the URL and bearer header, connect, and use **Tools** to list and call the read tools. Open the Inspector URL from its own terminal and keep its proxy on loopback. [MCP Inspector](https://modelcontextprotocol.io/docs/tools/inspector)
- **STDIO:** Set command `dotnet` with the absolute path to `ReportIntelligence.McpStdio.dll`. On Windows, the same-user credential file is supported. On other systems, pass `Workspace__DemoToken` in the launcher process environment and append `--environment-token` to enforce that credential source. Override `REPORTINTELLIGENCE_MCP_PORT` only if the demo listens on a different loopback port. The bridge accepts only the 59 named read tools even if the upstream advertises others. Publish and reinstall the updated launcher before connecting it to the Phase 7 host.

The demo token also authorizes the read-only API at `/api/v1` and OpenAPI at `/openapi/v1.json`. Use `nextOffset` to continue a tool page. Page sizes are capped at 20. Audit records record the tool name, actor, and request trace.

## Verify remote OAuth in authorized staging

Use an isolated HTTPS staging instance and a dedicated application database. Use approved synthetic fixtures only. Keep the loopback demo private. If only MCP should be reachable through a staging ingress, allow `/mcp` and `/.well-known/oauth-protected-resource/mcp` and keep dashboard and API routes internal.

1. Apply the reviewed [application migration](deployment.md). Use distinct Entra browser and API registrations and approved test-only credentials. Configure v2 access tokens for the API. Expose the delegated scope `api://<API client ID>/mcp.read`. Assign the test user `Reports.Read` or `Reports.Review` on the API enterprise application. Use the exact client redirect URL supplied by the chosen client and authorize the delegated API scope. [Microsoft Entra API scopes](https://learn.microsoft.com/en-us/entra/identity-platform/quickstart-configure-app-expose-web-apis)
2. Set `Workspace__Synthetic=false`, `Mcp__ResourceUrl=https://<staging-host>/mcp`, and the exact hostname in `AllowedHosts`. Set the Entra and application database values from [the staging template](../configuration/staging.env.example), with secrets supplied at runtime.
3. Make an unauthenticated MCP POST. Expect HTTP 401 and a Bearer challenge containing `resource_metadata`. GET that URL and verify `resource`, the tenant-specific v2 issuer in `authorization_servers`, and the full delegated scope in `scopes_supported`. Open the issuer's OIDC discovery document at `https://login.microsoftonline.com/<tenant-id>/v2.0/.well-known/openid-configuration` and verify the issuer and client-required PKCE metadata.
4. In an eligible ChatGPT web account, open **Plugins**, select **+ → Add custom MCP server**, select an authorized Secure MCP Tunnel or approved staging endpoint, then select **OAuth**. Use the registered client settings and complete interactive sign-in and consent. Alternatively start a compatible OAuth MCP client that supports your Entra client registration.
5. In the new chat, ask the plugin to run `get_system_status`; check the tool actually returns the status. Test `get_report_catalog` before granting resources to verify it returns an empty list. To verify remote retrieval of evidence, provision only controlled staging fixtures and matching resource grants before calling the catalog and investigation tools. Record client surface, tool names, test result and audit trace ID without recording bearer tokens. [ChatGPT plugin connection](https://developers.openai.com/plugins/deploy/connect-chatgpt) · [OAuth requirements](https://developers.openai.com/plugins/build/auth) · [Secure MCP Tunnel](https://developers.openai.com/api/docs/guides/secure-mcp-tunnels)

The public Entra organizations discovery response exposed authorization and token endpoints and omitted the PKCE methods field. Microsoft documents PKCE in its code flow, and the C# MCP OAuth client checks for an explicit S256 advertisement during discovery. Verify the actual tenant metadata with the intended client before calling the remote flow compatible. [Observed Entra metadata](https://login.microsoftonline.com/organizations/v2.0/.well-known/openid-configuration) · [Microsoft code flow](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-auth-code-flow) · [C# MCP PKCE checks](https://csharp.sdk.modelcontextprotocol.io/v2/concepts/transports/transports.html#oauth-pkce-metadata-validation)

Authorized tenant configuration is needed for live token exchange. Automated tests exercise resource discovery, signed fixture-token role/scope/audience checks, and resource segregation. See [MCP troubleshooting](mcp-troubleshooting.md).
