# Database Connections and technical evidence

Phase 5 adds database and repository sources to the existing report and Teams workspace. A deployment operator approves the endpoint, environment, identity and scope in configuration. A browser administrator with `Reports.Admin` registers the profile, tests or discovers it, selects individual resources, and captures snapshots. Readers use the existing browser or machine roles and exact grants on each evidence resource.

| Provider | Discovery and metadata | Definitions and dependencies | History | Runtime |
| --- | --- | --- | --- | --- |
| SQL Server | Approved scopes and catalog objects, columns, constraints, indexes and parameters | Visible module source, catalog edges and ScriptDom references | Inspection snapshots | Fixed aggregates when separately enabled in Development or Test |
| Oracle | Approved objects, columns, indexes, constraints, members and arguments | Visible PL/SQL and view text, catalog edges and synonyms | Inspection snapshots | Disabled |
| Git | Approved local branch and paths | Regular committed blobs and static reporting references | Reachable commits, bounded file history and snapshots | Disabled |
| GitHub | Approved repository, branch and paths | Committed regular files through GET | Recent path commits and snapshots | Disabled |
| SVN and VisualSVN | Approved HTTPS origin, paths and revision ceiling | Versioned file text and static references | Bounded logs and snapshots | Disabled |
| Directory and network share | Approved server paths and extensions | Read-only text and static references | Inspection snapshots | Disabled |

1. Apply the application database migration using the [deployment guide](deployment.md). Configure the Entra browser role and tenant as described in [resource access](resource-access.md).
2. Add an approved `Technical:Profiles` entry. Use an exact tenant GUID and environment, a unique profile ID, and precise schemas and objects or repository paths. Store credential values in a protected environment injection mechanism. Begin from [the example configuration](../configuration/technical.staging.example.json). Metadata connections must use a separate restricted identity from the application database.
3. In Database Connections or Repository Connections, register that profile using its configured environment. Use **Test connection** to verify authorized discovery without registering objects. Select **Discover approved resources**, then **Select** next to the objects or files you want to inspect.
4. Capture a snapshot. The object explorer shows available source, parameters or file history, fingerprint, and related report paths. Search uses granted names and current source text. Use **Associate report** with an already inspected report ID in the same environment to permit cross-source resolution.
5. Open Dependency Explorer for forward or reverse paths. Access can be revoked immediately by disabling the source, removing selection, disabling the deployment profile, or removing the applicable exact grant.

To try the workflow through the local demo, register `synthetic-database` and `synthetic-source-files` in Development. Inspect `demo.GetDepartmentTotals`, `demo.UnitSales`, `demo.NetAmount`, `demo.DepartmentSales` and `demo.Departments` for a full dependency demonstration. Inspect the Oracle-style `DEMO.REPORTING` specification and body and `DEMO.SALES` in the same synthetic profile. The Oracle-style fixtures model evidence returned by an adapter and do not connect to Oracle. Use `v2` for the synthetic procedure's changed calculation.

For a runnable report path, inspect the bundled UnitTotals RDL from the existing Report Sources walkthrough, associate it with the synthetic database and inspect `demo.DepartmentSales`. The automated three-format scenario uses copies of the fixture reports with synthetic references to the shared procedure and a PBIX stand-in plus its approved PBIP import. Compare two captured versions using their snapshot IDs.

Successful captures are immutable. A failed or inaccessible read records a sanitized failure and leaves the previous snapshot current. If a dependency changes during explicit recapture, linked investigations can become outdated. There is no database DDL, refresh or repository mutation workflow. See [database security](database-security.md), [validation](database-validation.md) and [impact analysis](impact-analysis.md).
