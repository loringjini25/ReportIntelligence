# ReportIntelligence

Build a read-only reporting investigation assistant. Start with PROGRESS.md and use ARCHITECTURE.md and IMPLEMENTATION_PLAN.md to identify the next tested feature.

Run dotnet restore ReportIntelligence.sln, dotnet build ReportIntelligence.sln, and dotnet test ReportIntelligence.sln. Follow .editorconfig and use typed interfaces across provider boundaries.

Use develop and short-lived feature branches. Preserve main history. Use only synthetic data in Git and tests. Never commit credentials, change a monitored report, write to a business database, publish a report, send Teams messages, or deploy automatically. Store recommendations and reviews in the application database. Update progress, security and changelog when their facts change.