# Unified reporting investigation

Phase 4 adds registered sources and actual file inspection alongside the unchanged synthetic demonstration catalog. Evidence is parsed from approved PBIP/TMDL/PBIR and RDL files; it is not generated from the existing investigation proposals. Nothing executes report queries, embedded code, refresh, deployment or source edits.

## Local walkthrough

1. Start the [desktop demo](mcp.md). Open **Report Sources** at `/report-sources`.
2. Register name `Synthetic investigation`, type `Directory`, root `synthetic`, location `Investigation`, environment `Development`. Enable recursive discovery. Business area, developer and semicolon-separated Teams conversation associations are optional.
3. Select **Discover reports**. Report Explorer shows separate `UnitMetrics` (PBIP) and `UnitTotals` (RDL) registrations. Discovering again preserves their identities.
4. Enter source version `development-v1` and select **Inspect source** for each. The UI shows immutable snapshot IDs, source fingerprints, actual components, capability results and limitations.
5. For PBIP, search kind `Measure`, `ReportMeasure`, `Page`, `Visual`, `Relationship` or `PowerQuery`. `Occupancy %` is a local model measure; `Report Occupancy %` belongs to the report extension. For RDL, use `Dataset`, `Query`, `Parameter`, `Expression`, `TablixGroup` or `Layout`.
6. Use the authenticated MCP examples below. Discovery and inspection are browser administrator actions; MCP cannot register a source, inspect arbitrary paths, modify a report or approve a recommendation.

The demo database resets on restart. A non-demo host persists registrations and snapshots in the existing separate SQL Server application database.

## Capabilities

Y = implemented; C = conditional on separate approved evidence; M = metadata only; N = explicitly unsupported. Version comparison is performed by the application using authorized snapshots. Source discovery is an administration operation.

| Provider | Discovery | Metadata | Definition | Semantic model | Visuals | Static checks | Dependencies | Compare | Runtime | Queries | Render |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| PowerBiPbipProvider | Y | Y | Y | Y/C | Y | Y | Y | Y | N | N | N |
| PowerBiPbixProvider | Y | Y | C: PBIP import | C: TOM/import | C: import | C: import | C | Y | N | N | N |
| PowerBiDesktopProvider | C: registered endpoints | Y | N | Y | N | N | M | application | N | N | N |
| PowerBiServiceProvider | Y | Y | N | M: approved model | M: pages | N | M | Y | N | N | N |
| SsrsRdlProvider | Y | Y | Y | N | N | Y | Y | Y | N | N | N |
| PowerBiPaginatedReportProvider | Y | Y | Y: RDL | N | N | Y | Y | Y | N | N | N |
| SsrsReportServerProvider | Y | Y | Y: REST RDL | N | N | Y: RDL | Y/C | Y | N | N | N |
| PowerBiReportServerProvider | Y | Y | Y: RDL / N: PBIX | N | N | Y: RDL | Y/C | Y | N | N | N |

Local RDL uses `SsrsRdlProvider`; `PowerBiPaginatedReportProvider` shares its implementation and can be selected by a composition host. PBIP support recognizes documented schema families and reads the actual structural JSON; it does not run full JSON Schema semantic validation. TMDL uses Microsoft's TOM parser. Unsupported versions are recorded rather than treated as empty components. See [PBIP](pbip.md), [PBIX](pbix.md), [RDL](rdl.md), [Power BI Service](powerbi-service.md) and [SSRS](ssrs.md).

## Retrieval

Call `search_reports` and retain `id` and `current.id`. Supply them as `reportId` and `snapshotId` to `get_report_components`. Optional `kind` consolidates the separate page, visual, measure, table, dataset, parameter and layout operations. `get_report_source_evidence` accepts those IDs plus `componentId` and a character `offset`; it returns at most 6000 characters. Components include source-relative file names and JSON/TOM paths or XML element paths, never selectable absolute filesystem paths.

All reporting lists cap pages at ten. Component and comparison definitions truncate at 2000 characters; use source evidence chunks for longer expressions. `get_report_dependencies` distinguishes containment, resolved references, inferred DAX/SQL references and unresolved external objects. Clients can follow the returned graph edges, including cycles; no database dependency resolver or query executor is provided.

## Evidence and acceptance

Automated tests verify real synthetic file parsing, original source hashes, authenticated HTTP and process STDIO retrieval, source registration, version comparison, tenant/report/snapshot/component isolation, and Teams component associations with stale investigation detection. Browser smoke testing registered, discovered and inspected both bundled fixtures and displayed DAX and RDL expression viewers.

Power BI Service and Report Server integrations are tested with mock HTTP handlers. Live Desktop TOM, Microsoft cloud/report-server authentication, SQL staging migration, Graph/Entra, ChatGPT Desktop invocation and eligible custom MCP acceptance remain pending. Full DAX/SQL semantic validation, rendering, SOAP-only servers, arbitrary normalized PBIX exports, automatic workstation collection and database-level dependency analysis are unsupported. No confidential organizational source has been ingested or published.
