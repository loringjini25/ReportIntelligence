# Architecture

A single ASP.NET Core host serves the MVC dashboard, read-only API, and MCP Streamable HTTP transport. Domain records and application services sit behind those entry points. EF Core owns the application database. Provider projects own format- or service-specific reading. The Teams provider, classification abstraction, and scheduler have separate boundaries from transport and persistence.

The application processes data from configured sources. Report adapters produce capability and evidence records. Review actions write a status and an audit event in the application store. There is no execution path from a proposal or approval to a monitored source.

The local demonstration uses bundled synthetic data, a loopback boundary, and an in-memory application database. The standalone STDIO launcher discovers the same allowlisted read tools over authenticated loopback HTTP and forwards only those tool calls. The host stays the authentication, audit and data-access boundary for both transports.

Non-demo report and investigation access uses Entra tenant/object claims and resource grants from the separate SQL Server application database. This restriction is applied before pagination or loading investigation details, and applies to the browser, API and MCP. The desktop plugin contains the launcher and portable manifests. Local credentials live in the process environment or the current Windows user's DPAPI store. See [resource access](documentation/resource-access.md).

## Teams synchronization and intake

The administration surface obtains delegated Graph consent or uses an approved RSC allowlist. Discovery and explicit selection are separate. The worker checks configured due times and claims a durable per-conversation lease before any Graph read. Only a complete persistence operation advances the checkpoint. Transport failures leave the checkpoint available for replay and use sanitized run outcomes.

Teams versions and attachment metadata belong to messages. Change-request links associate those messages with existing investigation records. Classification and clarification records retain their own provenance. The inbox scopes source data by tenant and conversation grants and filters report candidates by report visibility. Established investigations continue to use their stricter investigation and report grants, and Teams-derived investigations also require conversation access.