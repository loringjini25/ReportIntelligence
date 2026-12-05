# Power BI Service read integration

This integration uses GET-only Power BI REST v1.0. Register only approved workspace IDs, using an operator-defined environment. Supply a short-lived access token through a protected environment variable; the application does not persist it or request broader OAuth consent.

```json
{
  "Reporting": {
    "Environments": [{
      "Id": "powerbi-test", "Kind": "PowerBiWorkspace", "Approved": true,
      "Endpoint": "https://api.powerbi.com/v1.0/myorg",
      "ApprovedContainers": ["11111111-1111-1111-1111-111111111111"],
      "WindowsAuthentication": false,
      "TokenEnvironmentVariable": "REPORTINTELLIGENCE_POWERBI_READ_TOKEN"
    }]
  }
}
```

The values are synthetic examples. Register source type `PowerBiWorkspace`, root/environment ID `powerbi-test`, location the approved workspace GUID. Discovery retrieves reports and report-to-model associations in that workspace; it does not enumerate all workspaces or tenant-admin APIs. Inspection retrieves report metadata and available pages. Dataset data sources and refresh history are read only if the semantic model GUID is independently listed in `ApprovedContainers` as well. No semantic model DAX definitions are invented from REST metadata. Refresh history is a GET; no refresh request exists.

Use delegated `Report.Read.All` for report/pages, and `Dataset.Read.All` only for separately approved model metadata. Workspace listing, if performed by an external administrator, uses `Workspace.Read.All`. Enforce upstream item access; app resource grants do not replace Microsoft permissions. Windows authentication must be false for this environment. Viewer membership, licensing/capacity, tenant service-principal settings, token audience and endpoint-specific permissions affect availability. Validate these in an approved test workspace; no licensing or tenant settings are changed automatically.

Microsoft's [Fabric get report definition endpoint](https://learn.microsoft.com/en-us/rest/api/fabric/report/items/get-report-definition) currently requires read and write permission and `Report.ReadWrite.All` or `Item.ReadWrite.All`. It is disabled under this read boundary. Use an explicitly approved local PBIP/RDL import instead. No export, publish, rebind, delete, query or refresh operation is exposed.

Responses are bounded at 1 MiB and catalog items at 1000; service continuation beyond that bound is not followed. Optional 403/404 page/model metadata becomes an explicit limitation. An expired token or other failure does not promote a snapshot. Replace the short-lived token through secret management and retry. Do not paste it into the UI or source configuration.

Mock handlers verify exact approved origins, workspace restrictions, GET-only behavior and no inspection of unapproved associated models. Live authentication and cloud discovery remain pending. See Microsoft's [reports](https://learn.microsoft.com/en-us/rest/api/power-bi/reports/get-reports-in-group), [pages](https://learn.microsoft.com/en-us/rest/api/power-bi/reports/get-pages-in-group), [data sources](https://learn.microsoft.com/en-us/rest/api/power-bi/datasets/get-datasources-in-group), and [refresh history](https://learn.microsoft.com/en-us/rest/api/power-bi/datasets/get-refresh-history-in-group) references.
