using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.SqlServer;

public sealed class SyntheticDatabaseInvestigationProvider : IDatabaseInvestigationProvider
{
    private static readonly (string Scope, string Name, string Kind, string Code, string[] Targets)[] Data =
    [
        ("demo", "DepartmentSales", "USER_TABLE", "CREATE TABLE demo.DepartmentSales (Department int, Amount decimal(12,2));", []),
        ("demo", "Departments", "USER_TABLE", "CREATE TABLE demo.Departments (Department int, Label nvarchar(80));", []),
        ("demo", "NetAmount", "SQL_SCALAR_FUNCTION", "CREATE FUNCTION demo.NetAmount(@Amount decimal(12,2)) RETURNS decimal(12,2) AS BEGIN RETURN @Amount * 0.95; END", []),
        ("demo", "UnitSales", "VIEW", "CREATE VIEW demo.UnitSales AS SELECT d.Label, demo.NetAmount(s.Amount) AS Amount FROM demo.DepartmentSales s JOIN demo.Departments d ON d.Department = s.Department;", ["DepartmentSales", "Departments", "NetAmount"]),
        ("demo", "GetDepartmentTotals", "SQL_STORED_PROCEDURE", "CREATE PROCEDURE demo.GetDepartmentTotals @Period int AS SELECT Label, SUM(Amount) AS Total FROM demo.UnitSales GROUP BY Label;", ["UnitSales"]),
        ("DEMO", "REPORTING", "PACKAGE", "PACKAGE REPORTING AS PROCEDURE TOTALS(P_PERIOD IN NUMBER); FUNCTION NET_AMOUNT(P_AMOUNT IN NUMBER) RETURN NUMBER; END REPORTING;", []),
        ("DEMO", "REPORTING", "PACKAGE BODY", "PACKAGE BODY REPORTING AS PROCEDURE TOTALS(P_PERIOD IN NUMBER) IS N NUMBER; BEGIN SELECT COUNT(*) INTO N FROM SALES; END; FUNCTION NET_AMOUNT(P_AMOUNT IN NUMBER) RETURN NUMBER IS BEGIN RETURN P_AMOUNT * 0.95; END; END REPORTING;", ["SALES"]),
        ("DEMO", "SALES", "TABLE", "CREATE TABLE SALES (AMOUNT NUMBER);", [])
    ];
    public bool Supports(TechnicalKind kind) => kind == TechnicalKind.SyntheticDatabase;
    public string[] Capabilities => ["Synthetic object discovery", "Definitions", "Parameters", "Dependencies", "Snapshots"];
    public string[] Limitations => ["Bundled synthetic definitions. No live database engine was contacted.", "Runtime business queries are disabled."];

    public Task<IReadOnlyList<TechnicalEntry>> DiscoverAsync(TechnicalProfile profile, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<TechnicalEntry>>(Data.Where(x => TechnicalEvidence.Allowed(profile, x.Scope, x.Name, x.Kind))
            .Select(x => new TechnicalEntry(x.Scope + "." + x.Name + ":" + x.Kind, x.Name, x.Scope, x.Kind)).ToArray());

    public Task<ProviderEvidence> InspectAsync(TechnicalProfile profile, TechnicalEntry entry, string? revision, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!TechnicalEvidence.Allowed(profile, entry.Scope, entry.Name, entry.Kind) || revision is not (null or "v1" or "v2"))
            throw new UnauthorizedAccessException();
        var row = Data.Single(x => x.Scope == entry.Scope && x.Name == entry.Name && x.Kind == entry.Kind);
        var code = revision == "v2" && row.Name == "GetDepartmentTotals" ? row.Code.Replace("SUM(Amount)", "SUM(Amount * 1.05)", StringComparison.Ordinal) : row.Code;
        TechnicalProperty[] properties = row.Kind switch
        {
            "SQL_STORED_PROCEDURE" => [new("Parameter", "@Period", "int")],
            "PACKAGE" or "PACKAGE BODY" => [new("Package member", "TOTALS", "Procedure"), new("Parameter", "TOTALS.P_PERIOD", "IN NUMBER"),
                new("Package member", "NET_AMOUNT", "Function"), new("Parameter", "NET_AMOUNT.P_AMOUNT", "IN NUMBER")],
            _ => []
        };
        var references = row.Targets.Select(t => new TechnicalReference(row.Scope, t, "Fixture dependency", Resolution.Parsed, "Bundled definition"))
            .Concat(row.Scope == "demo" ? SqlReferences.Parse(code) : []).Distinct().ToArray();
        return Task.FromResult(new ProviderEvidence(revision ?? "v1", code, null, properties, references, Limitations));
    }
}
