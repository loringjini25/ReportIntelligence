# Architecture

A single ASP.NET Core host serves the MVC dashboard, read-only API, and MCP Streamable HTTP transport. Domain records and application services sit behind those entry points. EF Core owns the application database. Provider projects own format- or service-specific reading. Integrations, AI and a background worker get independent boundaries as those phases are implemented.

The application processes data from configured sources. Report adapters produce capability and evidence records. Review actions write a status and an audit event in the application store. There is no execution path from a proposal or approval to a monitored source.

The initial local demonstration uses bundled synthetic data and an in-memory application database. Production setup requires a separate SQL Server database, enforced authentication, per-resource access control before ingesting real data, and credentials provisioned outside source control.