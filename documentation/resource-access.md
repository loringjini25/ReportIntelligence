# Workspace resource grants

In a non-demo deployment, Entra validates the connection and `Reports.Read` or `Reports.Review` gives access to the relevant transport. The database then scopes content to the verified `tid` and `oid` claims. Missing identity or grants denies access. Role membership alone grants zero resources.

The `ResourceGrants` migration adds a table keyed by tenant ID, object ID, resource kind, and exact case-sensitive resource ID. A report needs a report grant. A request and its findings, proposal, review history or review endpoint need both an investigation grant and a grant on its associated report. Lists filter before pagination. Grants are checked on each request.

The application has no grant-management MCP or API route. An authorized staging database administrator provisions or revokes rows in the application database. Grant kind `1` is a report and kind `2` is an investigation. Use the actual canonical IDs from the staging catalog. This example is for a synthetic staging fixture only.

```sql
INSERT INTO dbo.ResourceGrants (TenantId, ObjectId, Kind, ResourceId)
VALUES (@TestTenantId, @TestUserObjectId, 1, N'department-totals'),
       (@TestTenantId, @TestUserObjectId, 2, N'RI-103');
```

Use a principal with explicit authorization to manage grants. The application principal needs read access to this table. Keep non-demo deployments empty until the affected integrations and their source access are reviewed. The local demonstration has its own loopback boundary and in-memory store with synthetic data.

## Teams conversation grants

Selecting a discovered conversation assigns a `ConversationResourceGrants` record to the connection owner. The table is keyed by conversation ID, Entra tenant ID and object ID. An additional approved reader can be provisioned by an authorized database administrator. The reader's authenticated tenant must match the connection tenant. Message details, versions, attachments, requests and sync counts inherit the conversation grant. The preview route additionally requires connection ownership. Report and investigation access still use the independent grants above; a Teams intake item can show its own source to authorized conversation readers while removing report catalog candidates they lack permission to see.