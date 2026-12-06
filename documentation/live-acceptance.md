# Live acceptance

Phase 7 verification uses synthetic source files and requests, the fixture AI provider, HTTP and STDIO test clients, and a generated SQL Server migration. Treat approved manual observations, static source findings, mock-provider responses and actual runtime execution as distinct evidence.

| Integration | Current evidence and limitation | Required controlled acceptance |
| --- | --- | --- |
| AI providers | In-process fixture and deterministic tests. HTTP protocol tests use synthetic responses. Live model acceptance pending. | Approve an Ollama or API profile, model, synthetic data policy and budget. Run DAX, RDL and SQL investigations, check citations and technical quality, review proposals and record usage. |
| Application SQL Server | EF model and idempotent script verified. Live migration and restart persistence pending. | Select a dedicated staging application database, review backup/recovery and script, authorize migration, verify review, validation, scheduling and export history across restart. |
| ChatGPT Desktop and custom MCP | Authenticated HTTP and STDIO test clients verify tools. Desktop and eligible ChatGPT connection pending. | Install plugin in the approved desktop client, invoke authorized reads, and verify eligible remote client with OAuth. |
| Entra | Auth and metadata tests use test identities. Live token exchange pending. | Use approved tenant/app registration, signed tokens, exact redirect settings and scoped grants. |
| Teams and Graph | Synthetic synchronization and mocked Graph tests pass. Live retrieval pending. | Approve a test conversation and delegated or resource-specific consent, check checkpoints, edits and revocation. |
| Power BI Desktop and Service | Parsed PBIP and imported PBIX definition tests. Cloud HTTP mock-tested. Live TOM and Service pending. | Use approved Desktop model and staging workspace. Verify token renewal, snapshot capture and grants. Full cloud pagination and runtime DAX remain unsupported. |
| SSRS and Report Server | Local actual RDL parser and mock service tests. | Authorize a staging service to verify GET-based discovery and definitions. SOAP-only service, shared definitions expansion and automatic safe rendering remain unsupported. |
| SQL Server / Oracle monitored catalogs | Synthetic and protocol coverage. Live catalogs and SQL test aggregates pending. | Configure restricted catalog principals and an independently approved SQL Server test identity. Verify snapshots and scope against test objects. Oracle runtime remains unsupported. |
| Git, GitHub, SVN and VisualSVN | Actual disposable local Git fixtures and mock remote protocols. Live remote sources pending. | Verify approved read-only repository access, pinned revisions, source boundaries and independently scoped technical grants. |
| Workstation collection | Manual source inspection supported. Automatic collection unsupported. | Use an explicitly approved test workstation and collection scope when a collector is available. |
| Business query execution | Free-form SQL, PL/SQL and uncontrolled procedure execution are intentionally unavailable. | Record authorized external observations or use the existing fixed SQL Server browser test aggregate. |

Keep confidential data and external processing disabled unless the authorized test explicitly covers their operating requirements. [Deployment and migrations](deployment.md) · [Provider setup](ai-providers.md)
