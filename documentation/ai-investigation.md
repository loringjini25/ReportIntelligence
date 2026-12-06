# AI investigations

Open a mapped request from **Request Inbox** or **Workspace**, then select **AI investigation and review history**. Select a provider and scope and start the run. Refresh the status while the worker processes it. The run shows the pinned evidence, stage history, static findings, proposed changes, risks, validation and model usage. Use the proposal's editable-selection text box to copy the suggested code. A review changes the application record only.

## Synthetic walkthrough

1. Launch the Local demo profile and register root `synthetic`, type `Directory`, location `Investigation`. Discover and inspect the **UnitTotals** report.
2. Connect the demo account under **Teams** and synchronize a reporting conversation. Use a mapped request involving the department subtotal or run the scripted scenario below, which supplies the exact UnitTotals request and a clarification containing an embedded instruction.
3. Choose **Synthetic fixture model** and **SsrsExpression**. The code comparison should show the actual `DepartmentSales` expression scope and the parsed `DepartmentGroup` replacement. Review the reported scope and test with a single department and several departments.
4. Open demo request `RI-102` and start a separate investigation. It should ask for the effective date and record zero model invocations. The Teams reviewer can confirm a date through intake when a linked request has current evidence.
5. Capture a newer report snapshot after modifying a copy of the synthetic file. An earlier run remains in history and approval of its stale proposal is blocked.

```powershell
dotnet test tests/ReportIntelligence.IntegrationTests -c Release --filter "FullyQualifiedName~AiRunUses|FullyQualifiedName~MissingEffectiveDate|FullyQualifiedName~CancellationResume"
```

Deterministic analysis and the fixture model are available in the loopback demo. The fixture model generates conditional proposals from parsed synthetic evidence. External adapters require an approved profile and live acceptance. Static findings and proposed validation remain marked as unexecuted runtime checks.
