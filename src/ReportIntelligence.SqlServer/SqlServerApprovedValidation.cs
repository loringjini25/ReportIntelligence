using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.SqlServer;

// Isolated from metadata providers and never exposed to MCP. Deployment controls write and execute permissions.
public sealed partial class SqlServerApprovedValidation : IApprovedValidationProvider
{
    private const string CheckTable = """
        SELECT TOP (1) CASE WHEN HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION')=1
            AND t.is_external=0 AND t.is_filetable=0 AND t.temporal_type=0 AND t.is_remote_data_archive_enabled=0
            AND t.is_memory_optimized=0
            AND NOT EXISTS (SELECT 1 FROM sys.security_predicates p WHERE p.target_object_id=t.object_id)
            AND (@column='' OR (c.column_id IS NOT NULL AND c.is_computed=0 AND c.encryption_type IS NULL AND c.user_type_id=c.system_type_id))
            THEN 1 ELSE 0 END,
            COALESCE(CONVERT(int,c.system_type_id),0)
        FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id
        LEFT JOIN sys.columns c ON c.object_id=t.object_id AND c.name COLLATE Latin1_General_100_BIN2=@column
        WHERE s.name COLLATE Latin1_General_100_BIN2=@schema AND t.name COLLATE Latin1_General_100_BIN2=@table
        """;

    public async Task<string> ReadAsync(TechnicalProfile source, ApprovedValidation operation, DateOnly? from, DateOnly? to, CancellationToken token)
    {
        if (source.Kind != Core.TechnicalKind.SqlServer || source.Environment is not ("Development" or "Test")
            || source.Validation is not { Enabled: true } validation
            || !validation.Operations.Contains(operation) || !Safe(operation.Schema) || !Safe(operation.Table)
            || !TechnicalEvidence.Allowed(source, operation.Schema, operation.Table, "USER_TABLE")
            || validation.User.Length == 0 || validation.SecretVariable.Length == 0
            || string.Equals(source.User, validation.User, StringComparison.OrdinalIgnoreCase)
            || string.Equals(source.SecretVariable, validation.SecretVariable, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Validation identity or scope is unavailable.");
        var sql = Query(operation, from, to);
        var secret = Environment.GetEnvironmentVariable(validation.SecretVariable);
        if (string.IsNullOrWhiteSpace(secret)) throw new InvalidDataException("Validation credential unavailable.");
        var options = new SqlConnectionStringBuilder
        {
            DataSource = source.Endpoint, InitialCatalog = source.Catalog, UserID = validation.User, Password = secret,
            Encrypt = SqlConnectionEncryptOption.Mandatory, TrustServerCertificate = false,
            PersistSecurityInfo = false, ApplicationIntent = ApplicationIntent.ReadOnly, ApplicationName = "ReportIntelligence Validation",
            ConnectTimeout = 5, ConnectRetryCount = 0
        };
        if (!string.IsNullOrEmpty(source.CertificateHost)) options.HostNameInCertificate = source.CertificateHost;
        await using var connection = new SqlConnection(options.ConnectionString);
        await connection.OpenAsync(token);
        await using (var check = new SqlCommand(CheckTable, connection) { CommandTimeout = 5 })
        {
            check.Parameters.Add("@schema", SqlDbType.NVarChar, 128).Value = operation.Schema;
            check.Parameters.Add("@table", SqlDbType.NVarChar, 128).Value = operation.Table;
            check.Parameters.Add("@column", SqlDbType.NVarChar, 128).Value = operation.Column ?? "";
            await using var reader = await check.ExecuteReaderAsync(CommandBehavior.SingleRow, token);
            if (!await reader.ReadAsync(token) || reader.GetInt32(0) != 1 || !AllowsType(operation.Operation, reader.GetInt32(1)))
                throw new InvalidDataException("The configured validation target is not an eligible base table or column.");
        }
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 5 };
        if (operation.Operation == ValidationOperation.DateRangeCount)
        {
            command.Parameters.Add("@from", SqlDbType.Date).Value = from!.Value.ToDateTime(TimeOnly.MinValue);
            command.Parameters.Add("@to", SqlDbType.Date).Value = to!.Value.ToDateTime(TimeOnly.MinValue);
        }
        var result = await command.ExecuteScalarAsync(token);
        return result is null or DBNull ? "No aggregate value" : Convert.ToString(result, CultureInfo.InvariantCulture) ?? "";
    }

    internal static string Query(ApprovedValidation operation, DateOnly? from, DateOnly? to)
    {
        if (!Safe(operation.Schema) || !Safe(operation.Table) || operation.Column is { } column && !Safe(column))
            throw new InvalidDataException("Validation identifiers must be simple approved identifiers.");
        if (operation.Operation != ValidationOperation.Count && operation.Column is null)
            throw new InvalidDataException("This operation requires an explicitly approved column.");
        if (operation.Operation == ValidationOperation.DateRangeCount)
        {
            if (from is null || to is null || to.Value.DayNumber - from.Value.DayNumber is < 1 or > 31)
                throw new InvalidDataException("A date range must span between 1 and 31 days.");
        }
        else if (from.HasValue || to.HasValue) throw new InvalidDataException("This operation does not accept a date range.");
        var table = $"[{operation.Schema}].[{operation.Table}]";
        var field = $"[{operation.Column}]";
        return operation.Operation switch
        {
            ValidationOperation.Count => $"SELECT COUNT_BIG(*) FROM {table}",
            ValidationOperation.DateRangeCount => $"SELECT COUNT_BIG(*) FROM {table} WHERE {field}>=@from AND {field}<@to",
            ValidationOperation.NullCount => $"SELECT COUNT_BIG(*) FROM {table} WHERE {field} IS NULL",
            ValidationOperation.DuplicateGroups => $"SELECT COUNT_BIG(*) FROM (SELECT {field} FROM {table} WHERE {field} IS NOT NULL GROUP BY {field} HAVING COUNT_BIG(*)>1) AS duplicate_groups",
            ValidationOperation.Sum => $"SELECT SUM(CONVERT(decimal(38,6),{field})) FROM {table}",
            _ => throw new InvalidDataException("Unsupported validation operation.")
        };
    }

    private static bool AllowsType(ValidationOperation kind, int type) => kind switch
    {
        ValidationOperation.Count or ValidationOperation.NullCount => true,
        ValidationOperation.DateRangeCount => type is 40 or 42 or 58 or 61,
        ValidationOperation.Sum => type is 48 or 52 or 56 or 60 or 106 or 108 or 122 or 127,
        ValidationOperation.DuplicateGroups => type is 36 or 40 or 42 or 48 or 52 or 56 or 104 or 106 or 108 or 127 or 167 or 175 or 231 or 239,
        _ => false
    };

    private static bool Safe(string identifier) => Identifier().IsMatch(identifier);
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,127}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Identifier();
}
