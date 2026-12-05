using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Data.SqlClient;
using ReportIntelligence.Core;
using ReportIntelligence.Oracle;
using ReportIntelligence.Reporting;
using ReportIntelligence.SqlServer;
using Xunit;

namespace ReportIntelligence.IntegrationTests;

public sealed class DatabaseProviderContractTests
{
    [Fact]
    public async Task ValidationRejectsUnsupportedRequestsBeforeTheConnectionCanOpen()
    {
        var safe = new ApprovedValidation { Id = "count", Schema = "demo", Table = "Sales", Operation = ValidationOperation.Count };
        var unsafeName = new ApprovedValidation { Id = "invalid", Schema = "demo", Table = "Sales with invalid punctuation!", Operation = ValidationOperation.Count };
        var validation = new ValidationProfile
        {
            Enabled = true, User = "test_validation", SecretVariable = "MISSING_FIXTURE_VALIDATION_SECRET", Operations = [safe, unsafeName]
        };
        var source = new TechnicalProfile
        {
            Kind = TechnicalKind.SqlServer, Environment = "Test", Endpoint = "fixture.invalid", Catalog = "Synthetic",
            Scopes = ["demo"], Objects = ["demo.Sales", "demo.Sales with invalid punctuation!"], Validation = validation
        };
        var adapter = new SqlServerApprovedValidation();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => adapter.ReadAsync(source, unsafeName, null, null, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => adapter.ReadAsync(source, safe, new(2026, 1, 1), null, default));
        var oracle = new TechnicalProfile { Kind = TechnicalKind.Oracle, Validation = validation, Environment = "Test" };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => adapter.ReadAsync(oracle, safe, null, null, default));
    }

    [Theory]
    [InlineData("SQL_STORED_PROCEDURE")]
    [InlineData("VIEW")]
    [InlineData("SQL_SCALAR_FUNCTION")]
    public async Task SqlServerReadsCatalogOnlyAndBindsNames(string kind)
    {
        const string name = "Report's Object";
        var sql = kind == "VIEW" ? "CREATE VIEW report.Sample AS SELECT * FROM data.Fact;" :
            kind == "SQL_SCALAR_FUNCTION" ? "CREATE FUNCTION report.Sample() RETURNS int AS BEGIN RETURN 1 END;" :
            "CREATE PROCEDURE report.Sample @Period int AS SELECT * FROM data.Fact;";
        var calls = new List<string>();
        var provider = new SqlServerInvestigationProvider(_ => new FakeConnection((query, parameters) =>
        {
            calls.Add(query);
            Assert.StartsWith("SELECT", query.TrimStart(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(name, query);
            Assert.Equal(name, parameters["name"]);
            return query switch
            {
                _ when query.Contains("o.is_ms_shipped", StringComparison.Ordinal) => Rows(["report", name, kind, "2026-01-02T03:04:05", "2026-01-01T00:00:00"]),
                _ when query.Contains("sys.sql_modules", StringComparison.Ordinal) => Rows([sql]),
                _ when query.Contains("sys.parameters", StringComparison.Ordinal) => Rows(["@Period", "int", "4", "10", "0", "False"]),
                _ when query.Contains("sys.sql_expression_dependencies", StringComparison.Ordinal) =>
                    Rows(["data", "Fact", "", "", "42", "False", "Id"], ["dbo", "Other", "linked", "remote", "", "False", ""]),
                _ => Rows()
            };
        }));
        var profile = new TechnicalProfile { Kind = TechnicalKind.SqlServer, Scopes = ["report"], Objects = ["report." + name] };
        var obj = Assert.Single(await provider.DiscoverAsync(profile, default));
        var result = await provider.InspectAsync(profile, obj, null, default);
        Assert.Equal(sql, result.Definition);
        Assert.Contains(result.Properties, x => x.Category == "Parameter" && x.Name == "@Period");
        Assert.Contains(result.References, x => x.Resolution == Resolution.Catalog && x.Scope == "data");
        Assert.Contains(result.References, x => x.Resolution == Resolution.External && x.ExternalLocation == "linked.remote");
        var count = calls.Count;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => provider.InspectAsync(profile, obj with { Scope = "secret" }, null, default));
        Assert.Equal(count, calls.Count);
    }

    [Fact]
    public async Task OraclePreservesQuotedCaseAndReadsPackageMembersArgumentsAndExternalLinks()
    {
        var provider = new OracleInvestigationProvider(_ => new FakeConnection((query, p) =>
        {
            Assert.StartsWith("SELECT", query.TrimStart(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal("QuotedOwner", p["scope"]);
            Assert.Equal("MixedCase", p["name"]);
            Assert.DoesNotContain("MixedCase", query);
            return query switch
            {
                _ when query.Contains("FROM ALL_OBJECTS", StringComparison.Ordinal) => Rows(["QuotedOwner", "MixedCase", "PACKAGE BODY", "VALID", "2026-01-01T03:04:05", "2026-01-01T00:00:00"]),
                _ when query.Contains("FROM ALL_SOURCE", StringComparison.Ordinal) => Rows(["PACKAGE BODY \"MixedCase\" AS\n"], ["FUNCTION Total RETURN NUMBER IS BEGIN RETURN 1; END;\nEND;\n"]),
                _ when query.Contains("FROM ALL_PROCEDURES", StringComparison.Ordinal) => Rows(["Total", "1", ""]),
                _ when query.Contains("FROM ALL_ARGUMENTS", StringComparison.Ordinal) => Rows(["Total", "1", "0", "", "NUMBER", "OUT", "", ""]),
                _ when query.Contains("FROM ALL_DEPENDENCIES", StringComparison.Ordinal) => Rows(["DATA", "ORDERS", "TABLE", "REMOTE_LINK"]),
                _ => Rows()
            };
        }));
        var profile = new TechnicalProfile { Kind = TechnicalKind.Oracle, Scopes = ["QuotedOwner"], Objects = ["QuotedOwner.MixedCase"] };
        var obj = Assert.Single(await provider.DiscoverAsync(profile, default));
        var result = await provider.InspectAsync(profile, obj, null, default);
        Assert.Contains("FUNCTION Total", result.Definition);
        Assert.Contains(result.Properties, x => x.Category == "Package member" && x.Name.StartsWith("Total", StringComparison.Ordinal));
        Assert.Contains(result.Properties, x => x.Category == "Parameter" && x.Value.Contains("NUMBER", StringComparison.Ordinal));
        Assert.Contains(result.References, x => x.ExternalLocation == "REMOTE_LINK" && x.Resolution == Resolution.External);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => provider.InspectAsync(profile, obj with { Name = "MIXEDCASE" }, null, default));
    }

    [Fact]
    public async Task SqlServerTreatsUnavailableTextAsMissingEvidence()
    {
        var provider = new SqlServerInvestigationProvider(_ => new FakeConnection((query, _) => query.Contains("o.is_ms_shipped", StringComparison.Ordinal)
            ? Rows(["demo", "Opaque", "SQL_STORED_PROCEDURE", "", ""]) : Rows()));
        var profile = new TechnicalProfile { Kind = TechnicalKind.SqlServer, Scopes = ["demo"], Objects = ["demo.Opaque"] };
        var obj = Assert.Single(await provider.DiscoverAsync(profile, default));
        var result = await provider.InspectAsync(profile, obj, null, default);
        Assert.Null(result.Definition);
        Assert.Contains(result.Limitations, x => x.Contains("unavailable", StringComparison.Ordinal));
    }

    private static DbDataReader Rows(params string[][] rows)
    {
        var table = new DataTable();
        for (var i = 0; i < (rows.FirstOrDefault()?.Length ?? 1); i++) table.Columns.Add("Column" + i, typeof(string));
        foreach (var row in rows) table.Rows.Add(row.Cast<object>().ToArray());
        return table.CreateDataReader();
    }

    private sealed class FakeConnection(Func<string, Dictionary<string, string>, DbDataReader> execute) : DbConnection
    {
        private ConnectionState state;
        [AllowNull] public override string ConnectionString { get; set; } = "";
        public override string Database => "Fixture";
        public override string DataSource => "Fixture";
        public override string ServerVersion => "Fixture";
        public override ConnectionState State => state;
        public override void Open() => state = ConnectionState.Open;
        public override void Close() => state = ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => new FakeCommand(this, execute);
    }

    private sealed class FakeCommand(DbConnection connection, Func<string, Dictionary<string, string>, DbDataReader> execute) : DbCommand
    {
        private readonly SqlCommand parameters = new();
        [AllowNull] public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = connection;
        protected override DbTransaction? DbTransaction { get; set; }
        protected override DbParameterCollection DbParameterCollection => parameters.Parameters;
        protected override DbParameter CreateDbParameter() => new SqlParameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => execute(CommandText,
            Parameters.Cast<DbParameter>().ToDictionary(p => p.ParameterName.TrimStart('@', ':'), p => (string)p.Value!));
        public override void Prepare() => throw new NotSupportedException();
        public override void Cancel() { }
        public override int ExecuteNonQuery() => throw new NotSupportedException();
        public override object ExecuteScalar() => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) parameters.Dispose();
            base.Dispose(disposing);
        }
    }
}
