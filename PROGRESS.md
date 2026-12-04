# Development status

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
2. Implement live PBIX semantic metadata and authorized export import, deeper PBIP coverage, and SSRS and Power BI access. Add approved catalog alias and relationship management interfaces as needed.
3. Add SQL Server and Oracle reporting metadata, Git/SVN history, and dependency analysis using separate read-only identities.
4. Add the approved AI provider workflow, expanded bilingual evaluation, evidence-backed proposals, summaries and exports.