# Installation and deployment

Use the local demo for evaluation. The local demo uses an in-memory EF store. The SQL Server application store, Entra settings and non-demo host require a configured development or staging environment for live verification.

## Application database

Provision a dedicated ReportIntelligence SQL Server database using a trusted certificate. Configure ConnectionStrings__Workspace through your local environment or a secret manager. Use a scoped database owner for the migration and a separate application principal with permissions restricted to the ReportIntelligence tables. Keep the application connection separate from any future reporting source connection.

Generate a migration script for DBA review:

```sh
dotnet tool restore
dotnet ef migrations script --idempotent --project src/ReportIntelligence.Data --startup-project src/ReportIntelligence.Web --output artifacts/workspace.sql
```

Apply the reviewed script to the application database. The host does not automatically apply SQL Server schema changes.

## Entra and HTTPS

Use a single-tenant browser app registration and a distinct API registration with v2 access tokens. Configure the browser redirect URI ending in /signin-oidc and app roles Reports.Read and Reports.Review. Assign those roles only to approved test users. Use the environment settings in [the configuration template](../configuration/staging.env.example). Keep secrets in the deployment secret store. Bind HTTPS and set AllowedHosts to the exact host names.

The current non-demo host starts with an empty report catalog. Provision the [resource grants](resource-access.md) migration before exposing any real reporting data. Teams conversation authorization, tenant consent and operating instructions are covered in the [Teams guide](teams.md). Live staging gates are tracked in [PROGRESS.md](../PROGRESS.md).

## Offline installation

Build and publish with an approved .NET SDK and NuGet mirror or local package source. The publish output bundles the synthetic reports and dashboard assets. Verify the package sources and install a supported ASP.NET Core 10 runtime on the host. The local demonstration requires no source-system access after restore.

## GitHub Actions

CI builds and tests main and develop pushes and pull requests. It runs the NuGet dependency audit and Gitleaks secret scan, and publishes a build artifact and test results. Deployment is an explicit operator task.