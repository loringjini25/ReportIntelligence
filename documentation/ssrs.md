# SSRS and Power BI Report Server

Configure a separate approved environment for every server and environment. The current network adapter supports REST v2.0 on SSRS 2017+ and compatible Power BI Report Server versions. SOAP-only servers are explicitly unsupported; use an authorized local definition import instead.

```json
{
  "Reporting": {
    "Environments": [{
      "Id": "ssrs-test", "Kind": "SsrsServer", "Approved": true,
      "Endpoint": "https://reports.example.test/reports/api/v2.0",
      "ApprovedContainers": ["/Synthetic"], "WindowsAuthentication": true
    }]
  }
}
```

Use `Kind=PowerBiReportServer` for that provider. On Report Sources, choose the matching source type, root/environment ID, and an exact approved folder such as `/Synthetic`. HTTPS is required. Redirects and proxies are disabled; configure the final canonical API endpoint. Windows authentication uses the application's approved service account (`UseDefaultCredentials`); run it with a Browser/content-read role, not Publisher or Content Manager. Approved production metadata access needs its own restricted account and environment configuration. Explicit credentials are not accepted through forms; provision the service identity through operating-system/service management.

Discovery reads `CatalogItems`, filters returned items to the approved folder, and registers separate native server IDs without merging equal names. Inspection rechecks the report's server path, retrieves report metadata and RDL via `GET Reports(<guid>)/Content/$value`, then parses a temporary separate definition. Report Server PBIX items expose catalog metadata only; they are not treated as decoded PBIX models or visuals. No binary export, report execution or render endpoint is called.

Local shared `.rsd`/`.rds`/subreport imports are supported by the static parser. Shared server-side dataset/source/subreport definitions are not automatically fetched in this release and remain unresolved references. Server definitions expose their parameter mappings and modification metadata where available. Multiple configured server origins remain separate sources. Catalog responses are bounded to 1 MiB/1000 reports; large catalogs require narrower approved/import workflows. There is no claim of full server catalog pagination or SOAP dependency resolution.

Mock tests verify GET metadata and RDL definition retrieval without execution. Live Windows/service authentication and server-version compatibility require staging verification. A report dataset or custom code can have side effects: runtime execution stays disabled even when an administrator inspects a report. See Microsoft's [Report Server REST overview](https://learn.microsoft.com/en-us/rest/api/power-bi-report/) and [catalog endpoints](https://learn.microsoft.com/en-us/rest/api/power-bi-report/catalog-items).
