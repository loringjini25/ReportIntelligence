# ReportIntelligence

Investigate reporting requests, inspect static report evidence, compare existing and proposed code, and record human review decisions. The .NET 10 demonstration includes three synthetic requests for a PBIX export, a PBIP project sample, and an RDL report.

## Start the demo

Install a supported .NET 10 SDK. Open ReportIntelligence.sln in Visual Studio 2026 and launch ReportIntelligence.Web using the **Local demo** profile. From a terminal:

```sh
dotnet restore ReportIntelligence.sln
dotnet run --project src/ReportIntelligence.Web --launch-profile 'Local demo'
```

Open [the local dashboard](http://127.0.0.1:5074). Review decisions reset when the demo restarts. The demo browser UI is loopback-only and uses bundled synthetic data. Connect Codex or a compatible MCP client, or build the local desktop plugin, using the [authenticated MCP setup](documentation/mcp.md).

## Verify

```sh
dotnet build ReportIntelligence.sln --configuration Release
dotnet test ReportIntelligence.sln --configuration Release --no-build
```

See [deployment and SQL migrations](documentation/deployment.md), [architecture](ARCHITECTURE.md), [the implementation plan](IMPLEMENTATION_PLAN.md), and [current development status](PROGRESS.md).