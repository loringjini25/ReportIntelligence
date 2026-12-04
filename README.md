# ReportIntelligence

Investigate reporting requests, inspect static report evidence, compare existing and proposed code, and record human review decisions. The .NET 10 demonstration includes a three-format report catalog and a synthetic Teams integration with an investigation inbox.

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

```sh
dotnet build ReportIntelligence.sln --configuration Release
dotnet test ReportIntelligence.sln --configuration Release --no-build
```

See [deployment and SQL migrations](documentation/deployment.md), [architecture](ARCHITECTURE.md), [the implementation plan](IMPLEMENTATION_PLAN.md), and [current development status](PROGRESS.md).