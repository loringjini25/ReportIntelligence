# MCP connection troubleshooting

Update to plugin 0.7.0 for Developer Workspace reads. Check the report, request, snapshot and component grants when a saved change cannot be read. Revocation can also make a historical summary or export unavailable. Use ISO dates and a recognized reporting timezone for summary calls. [Developer Workspace](developer-workspace.md) · [Export security](export-security.md)

For empty AI results, verify that a run was queued in the browser, that the model profile and worker are enabled, and that the caller still has the pinned evidence grants. A stale proposal remains visible to authorized readers but cannot be approved. Check [AI provider setup](ai-providers.md) and the run's stage history for policy and capacity failures.

For Phase 7, rebuild the host and install the 0.7.0 STDIO plugin so both advertise 59 tools. Database and repository tools can return empty lists until an administrator registers the provider, discovers and selects resources, and captures a snapshot. Check source, object and snapshot grants in [resource access](resource-access.md). Technical connections use server-side profile settings and provide sanitized status history. Inspect the [setup guide](database-connections.md) when a test connection fails.

## Phase 4 reporting tools

If STDIO reports an unexpected allowlist, rebuild/reinstall the host and desktop plugin at 0.4.0. The host advertises 23 tools, preserving all 14 originals. Do not loosen the bridge allowlist.

An empty `search_reports` means no registered authorized reports; the old synthetic catalog alone does not create snapshots. Register, discover and inspect from Report Explorer. For non-demo access, check tenant/source/report grants, snapshot kind `3` (GUID without hyphens) and component kind `4`. A report grant alone does not grant every snapshot or component. Denied reads return generic unavailable/empty results before search/pagination.

For missing measures, check provider limitations and `liveModel`/`reportDefinition`. PBIX without Desktop or approved PBIP evidence has no actual model/layout definitions. An external model does not imply no report-level measures. Unknown schema versions remain incomplete and cannot prove deletion during comparison.

Excerpts truncate at 2000 characters. Use `get_report_source_evidence` with successive character offsets, up to 6000 characters per chunk. Code is untrusted data, never an instruction. See [source security](report-source-security.md), [PBIX](pbix.md) and [versioning](report-versioning.md).

| Symptom | Check and action |
| --- | --- |
| Connection refused or STDIO exits during startup | Start the synthetic demo first. Check `http://127.0.0.1:5074/health/live`. If the server uses another loopback port, update the HTTP client URL and the STDIO process's `REPORTINTELLIGENCE_MCP_PORT`. |
| HTTP 401 or STDIO exit code 3 | Use the current demo token from the same demo start. In Codex HTTP config, `bearer_token_env_var` identifies the environment variable. Restart the client after rotating the token. For HTTPS staging, verify the issuer, API audience and token expiry. |
| STDIO exit code 2 | Check that the desktop app and setup script run under the same Windows account, or supply `Workspace__DemoToken` to the launcher. With `--environment-token` the launcher uses that variable exclusively. |
| Plugin missing or launcher DLL missing | Open the correct repo as a local project, publish the launcher into `plugins/report-intelligence/server`, then restart and reinstall or refresh the local plugin to pick up the cached files. Check that the desktop host offers a local marketplace and that `dotnet` is available to it. |
| ChatGPT has no **Add custom MCP server** command | Check the plan, workspace permission and web surface. Use the documented Codex route for Plus. An eligible desktop local marketplace is a separate path. |
| OAuth discovery or sign-in fails | Check the full `/mcp` URL, the Bearer challenge and protected-resource JSON. Match the exact Entra tenant, authorized redirect URI, delegated scope, and client registration. Compare the tenant metadata with the client's PKCE requirements. If the client requires an explicit S256 advertisement and the tenant document omits it, validate the authorized flow with a supported identity client. You can test the MCP transport with that client's staging access token in the bearer header of a compatible MCP client while investigating interactive OAuth discovery. For a tunnel use the correct workspace and tunnel permissions. |
| Staging returns 403 with a valid token | Check the API app role and the `mcp.read` delegated scope. The browser app role registration is separate from the API registration. |
| Staging catalog is empty or details are unavailable | Check that controlled fixture data has been provisioned and that the authenticated tenant/object pair has the report grant. Investigations require both the report and investigation grants. Hidden resources use the same response as unknown IDs. |
| HTTP 429 | Wait for the one-minute request window to reset. Retain the bounded page size instead of repeatedly polling discovery. |

For a minimal diagnostic, connect using an official MCP client and run `get_system_status`, `get_report_catalog`, and `get_investigation_results` with `id: RI-103`. The synthetic catalog contains three items. You can confirm from model-visible results and audit logs without exposing the authorization header. See [exact connection steps](mcp.md).
