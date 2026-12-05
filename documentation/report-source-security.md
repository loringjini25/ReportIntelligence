# Report source security and setup

Non-demo installations start with no approved roots or reporting environments. Configure roots through server configuration, never through MCP. The browser requires `Reports.Admin` for source registration, discovery, enable/disable, aliases, source associations and inspection. Readers require `Reports.Read` or `Reports.Review`, plus exact resource grants. Review actions still write only internal application records.

## Approved filesystem roots

Supply configuration through environment variables or protected deployment configuration, for example:

```json
{
  "Reporting": {
    "Roots": [
      { "Id": "approved-import", "Path": "D:\\ReportIntelligenceImports", "AllowNetwork": false }
    ],
    "DesktopConnections": [],
    "Environments": []
  }
}
```

Create the directory explicitly. Give the application service identity read/list permissions on the source tree, without write/modify/delete rights. Give that identity write access only to its application database, protected key directory and restricted temporary storage. Use an administrator-controlled copy/import workflow to put approved workstation files into the root; the application does not browse client disks. On Linux, mount approved source directories read-only. On Windows/SMB, enforce both NTFS and share read permissions. A UNC root additionally requires `AllowNetwork=true`; do not configure writable shares or broad home-directory roots.

Choose the configured root ID and a relative location such as `TeamA/Reports` or `TeamA/Report.pbip` on Report Sources. The root itself is not a selectable source; register a child directory/file. An enabled source permits explicit discovery and inspection. There is no automatic recursive scan or confidential ingestion at startup.

Registration grants source ownership to the registering administrator. Discovery grants that owner each newly created report. Inspection grants that owner the new snapshot and its components. Further grants require approved application-database administration; no arbitrary grant-management endpoint is exposed. Existing report/investigation grants are preserved.

## Resource authorization

Every reporting read checks the authenticated tenant, source membership, report grant and exact snapshot ownership/grant before component filtering, search, pagination or comparison. Non-demo component reads additionally require exact component grants. For snapshot grant kind `3`, use the GUID without hyphens (`N` format). Component grant kind `4` uses the returned 32-character component ID. Both tenant and object ID must match. Give another reader an explicit `ReportSourceGrants` row as well as report, snapshot and component grants. Grant the required investigation and Teams conversation independently when sharing request associations.

Do not grant an entire raw TMDL/JSON/XML container while intending to hide its children. The reader suppresses containing definitions if enclosed components lack grants, and suppresses raw TMDL and JSON containers whenever the snapshot has restricted components. The legacy catalog returns bounded component evidence and excludes raw report/model/layout containers. Dependency edges with restricted endpoints are omitted. External model references remain evidence from the authorized report; the engine does not follow them into another model without explicit environment approval.

The application must insert grant rows when registering new owned resources. For the deployment database principal, allow SELECT/INSERT for grants and snapshot rows, with no UPDATE/DELETE on `ReportSnapshots`. Use a separate migration/retention principal for administration. Never give this principal access to reporting source databases for query execution.

## Parser boundaries

Local paths must remain beneath the approved canonical root. Rooted paths, traversal in user input, alternate streams, symbolic links, junctions and reparse-point ancestors are rejected. Documented relative project/shared references can resolve siblings within the approved root. Operator-controlled roots and filesystem ACLs must prevent concurrent link/directory substitution; this is not an untrusted multiuser upload directory. Files open with `FileAccess.Read`; PBIX binaries are hashed without extraction or decoding. ZIP/archive ingestion is not supported.

Definitions are limited to 1 MiB each; total buffered definitions to 32 MiB, discovery to 1024 supported files / 4096 entries / 24 directory levels, dependencies to 128 files / 12 levels, and components to 10,000. PBIX hashing caps the original at 512 MiB. Snapshots cap serialized evidence at 16 million characters. XML prohibits DTD/entity resolution. JSON has bounded depth. Temporary TOM copies are separate from source and are removed after parsing; secure and encrypt the temp volume and avoid shared writable temp trees.

Known credential fields and connection strings are masked before persistence. This is deterministic masking, not a general data-loss-prevention system: definitions themselves can contain confidential business logic or literal data. Only ingest approved definitions after access, retention and processing requirements are met. Snapshots live in the application database; never commit them to GitHub or include private data in CI artifacts. Source text, comments, embedded code and descriptions are untrusted data. No source instruction can authorize execution, an external AI transfer or modification. MCP grants explicitly authorize the connected client to receive the selected evidence; provision them only after approving that destination.

Reporting network origins and containers are operator-configured, approved and HTTPS-only. The shipped clients disable redirects and proxies and send GET requests only. Service bearer credentials come from named environment variables, never forms or database metadata; prefer short-lived tokens injected by a protected service identity. Report Server Windows authentication uses the restricted application service account. See [Power BI Service](powerbi-service.md) and [SSRS](ssrs.md).
