# Development status

## Phase 2 live connectivity

- Verified against the existing private repository at baseline `5d33b8a`. Development targets `develop`.
- A separate Codex CLI process signed in through ChatGPT completed all five MCP calls on both authenticated Streamable HTTP and the published local STDIO bridge. Both paths returned catalog IDs `department-totals`, `reservations`, and `weekly-revenue`. Both returned the saved RI-103 investigation and proposal `=Sum(Fields!Amount.Value, "DepartmentGroup")`.
- Added portable OpenAI plugin manifests, a repository-local marketplace and a CI plugin artifact. Windows desktop setup generates a per-run loopback bearer token and stores an encrypted DPAPI CurrentUser copy for the plugin launcher.
- Added deny-by-default resource grants by Entra tenant and object ID. The report list, findings, proposals, histories, and browser review workflow apply the same grants. The SQL Server migration script was generated locally.
- The 29 xUnit tests cover existing functionality, the spawned STDIO process with real loopback transport, missing and invalid credentials, OAuth metadata and fixture JWT checks, and resource isolation before pagination.

ChatGPT Desktop installation and invocation were not verified on this account. OpenAI's published custom-server creation path does not list Plus. The verified alternative is Codex CLI. The public Entra organizations metadata responded and omitted the PKCE methods field. Remote discovery and token exchange still need an authorized staging registration and test account. See the [connection and plan guide](documentation/mcp.md), [troubleshooting](documentation/mcp-troubleshooting.md), and [resource grants](documentation/resource-access.md).

## Earlier foundation

- .NET 10 Visual Studio solution, MVC dashboard, JSON API and OpenAPI, plus a separate in-memory synthetic workspace.
- Synthetic evidence for PBIX exports, PBIP project declarations, and static RDL. Internal review decisions and audit history.
- GitHub Actions build, automated tests, dependency audit, secret scan, and build artifacts.

## Next work

1. In approved staging, test OAuth discovery and token exchange against Entra and run an actual ChatGPT invocation from an eligible account. Verify the application database migration against the staging SQL Server.
2. Implement approved Microsoft Graph resource selection, conversation access grants, and synchronization with mocked paging, retry, reply, edit, and deletion cases before tenant acceptance.
3. Implement live PBIX semantic metadata and authorized export import, deeper TMDL/PBIR coverage, and SSRS and Power BI access under least privilege. Add report version snapshots.
4. Add SQL Server and Oracle reporting metadata, Git/SVN history, and dependency analysis using separate read-only identities.
5. Add AI provider routing, multilingual conversation analysis, business rules, evidence-backed proposals, scheduling, summaries and exports.

The Teams, Oracle, SqlServer, Repositories, AI and Worker projects are reserved for those implementations.