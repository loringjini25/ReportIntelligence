# Development status

## Phase 7 developer workspace

Individual proposal decisions, manual implementation, validation comparisons, historical business rules, authorized knowledge imports, opt-in summaries and six export formats are available. The synthetic evaluation exercises partial approval, stale sources, implementation snapshots, validation and revocation. HTTP and STDIO expose 59 authenticated reads. [Daily guide](documentation/developer-workspace.md) · [Live acceptance matrix](documentation/live-acceptance.md)

## Phase 6 AI investigations

The browser queues and reviews investigations against versioned Teams, report and technical evidence. Five network adapters and two in-process modes share structured output validation. The demo uses in-process modes with synthetic data. Source versions and access are checked again before approval. Automatic intake requires explicitly configured rules. HTTP and STDIO expose 46 reads. See [AI investigation](documentation/ai-investigation.md), [evaluation](documentation/ai-evaluation.md) and [earlier live acceptance](#phase-5-technical-evidence).

Production provider acceptance and live SQL Server deployment of the Phase 6 migration remain pending. The synthetic evaluation exercises DAX, date-dependent business rules, RDL, shared SQL, Oracle PL/SQL, source changes, and security controls. Validation of proposed changes against live reporting systems remains pending.

## Phase 5 technical evidence

- Added database and repository administration, SQL Server and Oracle catalog readers, committed Git/GitHub/SVN/VisualSVN inspection and approved directory/share reading. Added technical snapshots and revision comparisons with independent grants.
- Added SQL and Power Query reference extraction, report and application dependency paths, reverse impact and Teams evidence associations. Reports, objects and snapshots must be independently authorized. Inspection changes mark linked reviews potentially outdated.
- Added 14 authenticated read tools with HTTP and STDIO retrieval. The browser supports predefined SQL Server test aggregates when separately enabled. Oracle runtime, free-form SQL, cross-dataset reconciliation and missing-record validation remain unsupported.
- Local Git operations and report file reads are exercised against actual disposable files and a repository. SQL Server and Oracle catalog contracts, GitHub and SVN use mocks; no live monitored credentials were supplied. The PBIX case uses approved PBIP definition import and does not verify live Desktop TOM.
- The Release build and 88 tests pass, preserving all 71 original cases. Checks cover both MCP transports, dashboard routes, Teams evidence, three-format impact, source preservation, validation denial and version comparison. The SQL Server script is idempotent and the application model matches its migration.

Phase 5 acceptance still requires restricted live SQL Server and Oracle test catalogs, an approved GitHub repository, and an approved SVN or VisualSVN server. Phase 2–4 acceptance and limits stay tracked below, including Teams/Graph, Entra, SQL Server application staging, ChatGPT Desktop/custom MCP, live Power BI and SSRS, SOAP-only servers, shared server definitions, cloud pagination, runtime DAX, rendering and automatic collection.

## Phase 4 unified reporting investigations

- Implemented Report Sources administration with approved server roots/environments, explicit discovery, read ownership, aliases, environment/business/developer metadata and Teams associations. Registrations remain distinct by source and path/native ID.
- Added actual PBIP/PBIR parsing, Microsoft TOM TMDL/model metadata, report-level measures, thin-report limitations, bounded RDL expressions/layout and local shared dependencies. PBIX uses an authorized PBIP copy or explicitly selected TOM interface. The old normalized PBIX export remains synthetic demonstration evidence.
- Added immutable snapshots, run outcomes, component/dependency/finding evidence, version comparison and stale investigation protection. Teams matching uses authorized inspected components and keeps ambiguous alternatives.
- Added Report Explorer with read-only highlighted viewers and comparison. Added nine consolidated reporting MCP tools, preserving all 14 originals; plugin 0.4.0 and STDIO use 23 tools.
- Release build and 71 tests pass, preserving all original 44. Tests retrieve actual synthetic PBIP/RDL definitions over authenticated HTTP and process STDIO, verify source hashes, version differences, tenant/report/snapshot/component isolation and Teams association/staleness. Browser smoke testing registered, discovered and inspected both fixtures and displayed DAX/subtotal expressions.
- Generated the idempotent SQL Server migration and verified no pending model changes. Dependency audit found no vulnerable packages. CI produces application/plugin/verification artifacts using synthetic fixtures only.

**Evidence status:** Actual synthetic file parsing is verified. Power BI Service and Report Server GET adapters are mock-tested, not live verified. Live Desktop TOM remains pending: no process or authorized open test PBIX was available. SOAP-only servers, server-side shared-definition expansion, full DAX/VB validation, full cloud pagination, execution/rendering and automatic collectors are unsupported. Source changes are detected on explicit reinspection.

**Outstanding acceptance:** Live Teams/Graph, Entra OAuth, SQL Server staging migration, reporting service authentication, ChatGPT Desktop invocation and eligible custom MCP connection require authorized environments. Confidential ingestion stays disabled until access, retention and processing requirements are approved. See [reporting](documentation/reporting.md) and provider guides.

## Phase 3 Teams and request management

- Implemented a GET-only Microsoft Graph provider for individual chats, group chats, team channels and replies, with delegated or explicitly configured resource-specific credentials and protected token persistence. Discovery precedes selection. Scheduling is opt-in.
- Added Teams Monitor, Conversation Explorer and Request Inbox. Added linked message versions, masked attachment metadata and restricted Graph-hosted image previews. Reviewers can correct, confirm, reject and merge intake requests and record a resolved effective date. Later evidence marks investigations potentially outdated.
- Added durable leases, checkpoint-based incremental sync, retries and persisted throttling, explicit deletion markers, and administrator purge. Teams reads enforce tenant and conversation grants before filtering and pagination; report and investigation grants continue to apply independently.
- Expanded the authenticated MCP allowlist to 14 read-only tools and updated the local desktop plugin package. The [Teams guide](documentation/teams.md) gives a synthetic end-to-end scenario and the Entra/Graph staging setup.
- Verified the loopback dashboard and API by connecting and synchronizing three synthetic conversations, repeating synchronization without new duplicates, and confirming the conflicting reservations dates. A separate Codex CLI session retrieved the conversations, matched request and both clarifications over authenticated HTTP and STDIO.
- The 44 xUnit tests include all 29 existing cases and cover Graph discovery and throttling, reply retrieval, edits and tombstones, duplicate ingestion, report matching and classification, scheduling and lease contention, resource segregation and credential protection. The synthetic demonstration exercises all three report formats and conflicting clarifications.

**Live acceptance:** Microsoft Teams sign-in, resource consent, and Graph retrieval need an approved test tenant, test conversation and credentials. This phase used synthetic data and mocked Graph traffic. Run the live acceptance checklist in the [Teams guide](documentation/teams.md) before ingesting confidential data.

## Outstanding Phase 2 acceptance

- ChatGPT Desktop plugin invocation.
- Live remote Entra OAuth discovery and token exchange.
- Live SQL Server staging migration.
- Eligible ChatGPT custom MCP connection.

The existing synthetic HTTP and STDIO paths remain available through Codex and compatible clients. OpenAI's public organizations metadata did not advertise a PKCE method; confirm the authorized tenant metadata and intended client's requirements during OAuth staging.

## Next work

1. Run the controlled Graph acceptance checklist and verify token renewal, SQL migrations and operating procedures in approved staging.
2. Verify live Desktop TOM, Power BI Service and Report Server adapters with approved test identities. Expand remaining Phase 4 coverage only after testing the implemented paths.
3. Run the Phase 5 monitored source acceptance in dedicated SQL Server, Oracle, GitHub and SVN environments.
4. Add the approved AI provider workflow, expanded bilingual evaluation, evidence-backed proposals, summaries and exports.
