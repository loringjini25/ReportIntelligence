# Security

The browser review handler writes an internal status and review history in one EF Core save. Reviews use optimistic concurrency and anti-forgery validation. There is no report publish, repository write, SQL execution, Teams send, or deployment action in the API or tool surface.

The local demo is enabled only in development or the in-process test environment. It checks the connection peer and uses a restrictive default host allowlist. API and MCP require a separate generated credential even when the loopback browser can read and review synthetic data. In non-demo mode, the host enforces HTTPS and uses separate signed-in browser and authenticated API policies with Entra app roles. Organizational resource-level authorization must be implemented before ingesting real data.

The initial providers read bounded bundled definitions. The RDL parser rejects DTDs and external entity resolution and omits embedded connection strings. Tool inputs select catalog IDs. Filesystem locations are application-selected and report references are treated as evidence. The repository and test artifacts contain synthetic data exclusively.

Use a private repository, restricted data and service accounts, and a secret manager. Report security issues privately to the repository owner. See [configuration and verification status](PROGRESS.md).