# Database validation

Use **Approved SQL Server aggregate** on a numeric scenario only after the corresponding change has been manually implemented. This browser action requires the review and reporting administration roles, a report-associated Development or Test source, a matching scenario environment, and a preconfigured operation. Enter the authorized source ID and operation ID. For a date-range count also supply the configured date bounds. See [database connection setup](database-connections.md) and [database security](database-security.md).

The existing isolated SQL Server adapter checks its restricted independent read identity and limits execution to configured aggregates over eligible base tables. Validation records retain that source and use its grant on subsequent reads. Use a manual observation or imported result for Oracle and other unsupported runtime sources. The UI and MCP reads do not accept free-form SQL, PL/SQL or procedure calls.

## Configure the test profile

Provision a dedicated login with CONNECT, database VIEW DEFINITION for the base-table safety check, and SELECT on only the approved tables or columns. Separate its identity and environment-secret binding from the metadata login. Use a stable test fixture with controlled table ownership. Keep write, EXECUTE and DDL permissions disabled for the login.

Set the test profile's `Validation.Enabled` to true and configure `User`, `SecretVariable` and unique operation IDs. Supply schema/table and a column where the operation requires one. Supported operations are record count, date-range count, null count, duplicate groups for one column, and limited numeric sum. Select and grant the table. Date ranges use an inclusive start, exclusive end and a maximum span of 31 days. The adapter checks ordinary base tables and eligible column types, binds dates as parameters and returns one scalar under short timeouts.

In live acceptance, use disposable data to verify all configured scalar results, denial of unapproved operations, invalid-date rejection and the separate login permissions. Keep Oracle runtime and free-form reconciliation execution pending. Approved imports can be compared by explicit keys inside the validation UI.
