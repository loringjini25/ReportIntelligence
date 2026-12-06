# ReportIntelligence

Investigate reporting requests, inspect registered PBIX, PBIP and RDL evidence, compare snapshots and record human review decisions. The .NET 10 application includes Report Sources, Report Explorer, actual PBIP/TMDL and RDL parsers, supported PBIX import/TOM paths, and a synthetic Teams integration. Source access is read-only.

## Start the demo

Install a supported .NET 10 SDK. Open ReportIntelligence.sln in Visual Studio 2026 and launch ReportIntelligence.Web using the **Local demo** profile. From a terminal:

```sh
dotnet restore ReportIntelligence.sln
dotnet run --project src/ReportIntelligence.Web --launch-profile 'Local demo'
```

Open [the local dashboard](http://127.0.0.1:5074). Review decisions reset when the demo restarts. The demo browser UI is loopback-only and uses bundled synthetic data. Connect Codex or a compatible MCP client, or build the local desktop plugin, using the [authenticated MCP setup](documentation/mcp.md).

## Try Teams request management

Open **Teams**, connect the synthetic account, discover and select individual conversations, then synchronize them. The **Request Inbox** shows classifications, possible reports, linked messages and conflicting clarifications. Follow the [Teams walkthrough and staging setup](documentation/teams.md) for exact configuration and permission requirements.

## Verify

Open **Report Sources**, register type `Directory`, root `synthetic`, location `Investigation`, and enable recursive discovery. Discover reports, then inspect `UnitMetrics` and `UnitTotals` from **Report Explorer**. Search `Measure`, `Page`, `Visual`, `Query`, `Parameter` or `Expression` to view actual parsed fixture definitions. See the [reporting walkthrough and capability matrix](documentation/reporting.md), [secure source setup](documentation/report-source-security.md), and [snapshot comparison](documentation/report-versioning.md).

The workspace has 59 authenticated read tools. Phase 7 adds developer tasks, per-change approvals, implementation and validation history, knowledge documents, developer summaries and exports. See the [daily developer guide](documentation/developer-workspace.md), [AI investigation walkthrough](documentation/ai-investigation.md), and [live acceptance matrix](documentation/live-acceptance.md).

Open **Databases** to register the `synthetic-database` profile and inspect its procedure, views and package. Open **Repositories** to inspect the bundled source-file examples. **Dependencies** traces authorized relationships and impact through captured report, database and repository evidence. Follow the [technical evidence walkthrough](documentation/database-connections.md).

```sh
dotnet build ReportIntelligence.sln --configuration Release
dotnet test ReportIntelligence.sln --configuration Release --no-build
```

See [deployment and SQL migrations](documentation/deployment.md), [architecture](ARCHITECTURE.md), [the implementation plan](IMPLEMENTATION_PLAN.md), and [current development status](PROGRESS.md).
