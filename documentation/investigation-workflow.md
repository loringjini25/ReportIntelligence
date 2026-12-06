# Investigation workflow

1. Open the Teams inbox and confirm the request, report mapping and intended behavior. Use the existing Teams review form to record an agreed effective date when applicable.
2. Inspect the authorized report and linked technical resources before starting. Check that the required component and snapshot grants exist.
3. Open the AI investigation center from the request, choose a provider and select a scope.
4. Review the recorded stages, source coverage, technical findings, code comparison and validation checklist. A partial result is useful for identifying missing evidence. Keep validation as pending until a human executes an approved test.
5. Approve, reject or request a revision inside the application. If evidence changed, create a new run. Start a new version after recording clarifications or inspecting new evidence.

Use Codex CLI over authenticated MCP to read saved AI results and compare them against original evidence. ChatGPT clients with custom remote MCP support require the approved OAuth deployment. External clients can do their own analysis using read tools and should label it separately from saved application results. [MCP connection guide](mcp.md)
