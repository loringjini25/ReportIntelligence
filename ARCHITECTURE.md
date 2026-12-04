# Architecture

A single ASP.NET Core host serves the MVC dashboard, read-only API, and MCP Streamable HTTP transport. Domain records and application services sit behind those entry points. EF Core owns the application database. Provider projects own format- or service-specific reading. Integrations, AI and a background worker get independent boundaries as those phases are implemented.

The application processes data from configured sources. Report adapters produce capability and evidence records. Review actions write a status and an audit event in the application store. There is no execution path from a proposal or approval to a monitored source.

The local demonstration uses bundled synthetic data, a loopback boundary, and an in-memory application database. The standalone STDIO launcher discovers the same five tools over authenticated loopback HTTP and forwards only those tool calls. The host stays the authentication, audit and data-access boundary for both transports.

Non-demo report and investigation access uses Entra tenant/object claims and resource grants from the separate SQL Server application database. This restriction is applied before pagination or loading investigation details, and applies to the browser, API and MCP. The desktop plugin contains the launcher and portable manifests. Local credentials live in the process environment or the current Windows user's DPAPI store. See [resource access](documentation/resource-access.md).