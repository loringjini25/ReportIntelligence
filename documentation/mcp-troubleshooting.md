# MCP connection troubleshooting

| Symptom | Check and action |
| --- | --- |
| Connection refused or STDIO exits during startup | Start the synthetic demo first. Check `http://127.0.0.1:5074/health/live`. If the server uses another loopback port, update the HTTP client URL and the STDIO process's `REPORTINTELLIGENCE_MCP_PORT`. |
| HTTP 401 or STDIO exit code 3 | Use the current demo token from the same demo start. In Codex HTTP config, `bearer_token_env_var` identifies the environment variable. Restart the client after rotating the token. For HTTPS staging, verify the issuer, API audience and token expiry. |
| STDIO exit code 2 | Check that the desktop app and setup script run under the same Windows account, or supply `Workspace__DemoToken` to the launcher. With `--environment-token` the launcher uses that variable exclusively. |
| Plugin missing or launcher DLL missing | Open the correct repo as a local project, publish the launcher into `plugins/report-intelligence/server`, then restart and reinstall or refresh the local plugin to pick up the cached files. Check that the desktop host offers a local marketplace and that `dotnet` is available to it. |
| ChatGPT has no **Add custom MCP server** command | Check the plan, workspace permission and web surface. Use the documented Codex route for Plus. An eligible desktop local marketplace is a separate path. |
| OAuth discovery or sign-in fails | Check the full `/mcp` URL, the Bearer challenge and protected-resource JSON. Match the exact Entra tenant, authorized redirect URI, delegated scope, and client registration. Compare provider metadata with the client's PKCE requirements. For a tunnel use the correct workspace and tunnel permissions. |
| Staging returns 403 with a valid token | Check the API app role and the `mcp.read` delegated scope. The browser app role registration is separate from the API registration. |
| Staging catalog is empty or details are unavailable | Check that controlled fixture data has been provisioned and that the authenticated tenant/object pair has the report grant. Investigations require both the report and investigation grants. Hidden resources use the same response as unknown IDs. |
| HTTP 429 | Wait for the one-minute request window to reset. Retain the bounded page size instead of repeatedly polling discovery. |

For a minimal diagnostic, connect using an official MCP client and run `get_system_status`, `get_report_catalog`, and `get_investigation_results` with `id: RI-103`. The synthetic catalog contains three items. You can confirm from model-visible results and audit logs without exposing the authorization header. See [exact connection steps](mcp.md).