# PBIX investigation

PBIX binary internals are not decoded or converted. Register the authorized `.pbix` file; the engine records a bounded SHA-256 source fingerprint. With no additional evidence it returns an explicit limitation, no invented components, and unsupported definition/model/runtime capabilities.

## Authorized report definition copy

Manually create an approved PBIP copy using Power BI Desktop, without overwriting the original PBIX. Place the complete PBIP and referenced report/model folders under the same approved import root. In Report Explorer's **Aliases and source associations**, enter the PBIP path relative to the PBIX directory. For example, `copies/UnitMetrics.pbip`. Save internal metadata and inspect. The result labels the interface as an authorized PBIP import and preserves the separate report-level and local model measures. The existing `weekly-revenue.export.json` remains a normalized synthetic demonstration only; arbitrary normalized exports are not accepted as actual PBIX investigation.

## Explicit Desktop model association

Use Microsoft's supported [external tools mechanism](https://learn.microsoft.com/en-us/power-bi/transform-model/desktop-external-tools) or a separately configured [Power BI Modeling/Authoring MCP](https://github.com/microsoft/powerbi-modeling-mcp) in `--readonly` mode to identify the intended Desktop localhost port and database. Register only that approved endpoint in server configuration:

```json
{
  "Reporting": {
    "DesktopConnections": [
      { "Id": "desktop-test-1", "DisplayName": "Authorized test report", "Port": 12345,
        "DatabaseId": "11111111-1111-1111-1111-111111111111", "ReportId": "R-actual-registered-id" }
    ]
  }
}
```

Replace all fixture identifiers with the exact manually approved values. Select `desktop-test-1` in the registered report's Desktop connection ID field. The provider requires an explicit ID even if only one instance exists; it never silently picks the first open report. Discovery is an abstraction over the approved endpoint registry, not automatic process/port scraping. The web host must run on the workstation that owns the Desktop connection. There is no remote workstation collector in this release.

TOM connects only to `localhost:<approved port>` and the selected database GUID, serializes semantic metadata and disconnects. It has no SaveChanges, model update, DAX query, refresh or execution path. Enforce upstream least privilege; the local Desktop process still runs with the Windows user's permissions and TOM does not create a separate read-only identity. Model definitions may include calculated tables/columns, measures, relationships, groups, partitions, M and data sources when exposed by TOM.

TOM does not supply report pages or visual layouts, and does not prove that no report-level measures exist. Report definitions and shared-model metadata are independent evidence sources. Runtime validation is always unsupported. Each result records the live-model and report-definition booleans and interfaces actually used. Changes to retrieved live metadata contribute to the fingerprint.

## Acceptance status

Tests cover multiple-instance selection, no-evidence capability results, thin-report imports and separate measure ownership using synthetic fixtures and a mock model reader. No Desktop process or authorized open test PBIX was available for live acceptance. Live TOM retrieval remains pending: manually open the approved test PBIX, verify its selected port/database, inspect, and compare actual measures/tables/relationships with Desktop. Hash the original before and after. Never substitute a synthetic export for this check.
