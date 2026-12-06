# Architecture

A single ASP.NET Core host serves the MVC dashboard, read-only API, and MCP Streamable HTTP transport. Domain records and application services sit behind those entry points. EF Core owns the application database. Provider projects own format- or service-specific reading. The Teams provider, classification abstraction, and scheduler have separate boundaries from transport and persistence.

The application processes data from configured sources. Report adapters produce capability and evidence records. Review actions write a status and an audit event in the application store. There is no execution path from a proposal or approval to a monitored source.

The local demonstration uses bundled synthetic data, a loopback boundary, and an in-memory application database. The standalone STDIO launcher discovers the same allowlisted read tools over authenticated loopback HTTP and forwards only those tool calls. The host stays the authentication, audit and data-access boundary for both transports.

Non-demo report and investigation access uses Entra tenant/object claims and resource grants from the separate SQL Server application database. This restriction is applied before pagination or loading investigation details, and applies to the browser, API and MCP. The desktop plugin contains the launcher and portable manifests. Local credentials live in the process environment or the current Windows user's DPAPI store. See [resource access](documentation/resource-access.md).

## Unified reporting investigations

Phase 7 uses the existing AI run and exact snapshot authorization to read per-proposal task state and append independently versioned workflow events. The Developer Workspace derives checklist and summary data from current grants and records observed validation with explicit provenance. Scheduled summaries save their contributing resource identities and recheck them on retrieval. Exports use a bounded dataset, same-owner download, expiry cleanup and a second source authorization check. [Developer structure and workflow](documentation/developer-workspace.md)

Phase 6 adds a hosted investigation queue, durable SQL Server slots and leases, immutable stage checkpoints, budget reservations, and versioned business rules. A scoped worker reconstructs the investigator's identity and uses the existing authorized reporting, Teams and technical services. The provider boundary receives a redacted packet and returns typed, citation-checked proposals. The browser rechecks pinned evidence before recording approval. MCP exposes saved results through the same grants. [Agent workflow](documentation/agent-workflow.md)

`IReportingProvider` declares discovery, metadata, definition, model, visual, static/runtime, dependency, comparison, query and render capabilities. Local PBIP, PBIX and RDL providers read `ReportInput`, a bounded approved-root boundary. TMDL uses Microsoft TOM over buffered temporary copies. RDL uses namespace-aware XML without entity resolution. `IRemoteReportingProvider` reads approved Power BI/Report Server origins through a GET-only HTTP boundary.

ReportSources and tenant/user source grants lead to distinct RegisteredReports. ReportSnapshots contain immutable typed component/dependency/finding JSON rather than duplicate tables for each format. ReportInspectionRuns retain sanitized outcomes; RequestComponentAssociations bind Teams evidence to snapshot/component IDs. Investigations gain snapshot and stale fields. One EF save promotes a completed snapshot and marks affected investigations stale when its fingerprint changes. Source files and business databases have no write path.

`ReportingEngine` shares authorization/read behavior between MVC and MCP. Source membership and exact tenant/report/snapshot/component grants precede filtering or comparison. The scoped registered catalog includes authorized metadata alongside the preserved demonstration catalog. Matching keeps ambiguous reports and attaches actual parsed components. STDIO uses the explicit 23-tool allowlist and authenticated HTTP boundary. See [reporting](documentation/reporting.md), [source security](documentation/report-source-security.md) and [versioning](documentation/report-versioning.md).

## Teams synchronization and intake

The administration surface obtains delegated Graph consent or uses an approved RSC allowlist. Discovery and explicit selection are separate. The worker checks configured due times and claims a durable per-conversation lease before any Graph read. Only a complete persistence operation advances the checkpoint. Transport failures leave the checkpoint available for replay and use sanitized run outcomes.

Teams versions and attachment metadata belong to messages. Change-request links associate those messages with existing investigation records. Classification and clarification records retain their own provenance. The inbox scopes source data by tenant and conversation grants and filters report candidates by report visibility. Established investigations continue to use their stricter investigation and report grants, and Teams-derived investigations also require conversation access.

## Technical evidence and dependency investigation

Database catalog readers use parameterized catalog commands through SqlClient or Oracle ODP.NET. ScriptDom supplies syntax-aware SQL references. Repository readers use committed Git objects, GitHub GET endpoints, restricted SVN operations or approved server directories. The application database contains typed technical registrations, resource selection, immutable snapshots, report associations, request evidence and inspection outcomes. Provider endpoints and credentials remain in deployment configuration.

The dependency engine combines authorized report snapshot edges with inspected object and file evidence. Resolution is constrained to approved connections and associated reports in the correct environment. Forward and reverse traversal is bounded and checks each node and snapshot. Request intake pins authorized evidence and keeps ambiguous report mappings. Source changes invalidate affected reviews conservatively. Fourteen additional read tools use the same HTTP authorization boundary and explicit STDIO allowlist. Browser-only approved aggregates use a separate, disabled-by-default SQL Server validation adapter.
