using System.Data.Common;
using System.Globalization;
using Microsoft.Data.SqlClient;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.SqlServer;

public sealed class SqlServerInvestigationProvider : IDatabaseInvestigationProvider
{
    private readonly CatalogReader reader;
    public SqlServerInvestigationProvider() : this(CreateConnection) { }
    public SqlServerInvestigationProvider(Func<TechnicalProfile, DbConnection> create) => reader = new(create);
    public bool Supports(TechnicalKind kind) => kind == TechnicalKind.SqlServer;
    public string[] Capabilities => ["Schema and object metadata", "Definitions", "Parameters", "Columns and constraints", "Catalog and parsed dependencies", "Snapshots"];
    public string[] Limitations => ["Runtime business queries are disabled.", "Encrypted definitions and insufficient metadata permissions can both return NULL.",
        "Dynamic SQL, cross-database and linked-server references are never followed."];

    private static DbConnection CreateConnection(TechnicalProfile profile)
    {
        var options = new SqlConnectionStringBuilder
        {
            DataSource = profile.Endpoint, InitialCatalog = profile.Catalog, Encrypt = SqlConnectionEncryptOption.Mandatory,
            TrustServerCertificate = false, PersistSecurityInfo = false, ApplicationIntent = ApplicationIntent.ReadOnly,
            ApplicationName = "ReportIntelligence Metadata", ConnectTimeout = Math.Clamp(profile.TimeoutSeconds, 1, 60),
            ConnectRetryCount = 0
        };
        if (!string.IsNullOrEmpty(profile.CertificateHost)) options.HostNameInCertificate = profile.CertificateHost;
        switch (profile.Authentication)
        {
            case "Windows": options.IntegratedSecurity = true; break;
            case "SqlPassword":
                options.UserID = profile.User ?? throw new InvalidDataException("Database user is required.");
                options.Password = profile.Secret();
                break;
            case "EntraToken": return new SqlConnection(options.ConnectionString) { AccessToken = profile.Secret() };
            default: throw new InvalidDataException("Unsupported SQL Server authentication.");
        }
        return new SqlConnection(options.ConnectionString);
    }

    private const string Scope = """
        SELECT s.name, o.name, o.type_desc, CONVERT(varchar(33),o.modify_date,126), CONVERT(varchar(33),o.create_date,126)
        FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id
        WHERE o.is_ms_shipped=0 AND o.type IN ('U','V','P','PC','FN','FS','FT','IF','TF','SN','TR','TA','TT')
          AND s.name COLLATE Latin1_General_100_BIN2=@scope AND o.name COLLATE Latin1_General_100_BIN2=@name
        ORDER BY o.type_desc
        """;
    private const string Object = """
        FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id
        WHERE s.name COLLATE Latin1_General_100_BIN2=@scope AND o.name COLLATE Latin1_General_100_BIN2=@name
          AND o.type_desc=@kind
        """;
    private const string Id = "(SELECT o.object_id " + Object + ")";
    private const string Columns = """
        SELECT c.name,t.name,c.max_length,c.precision,c.scale,c.is_nullable,c.is_identity,c.is_computed,d.definition,k.definition
        FROM sys.columns c JOIN sys.types t ON t.user_type_id=c.user_type_id
        LEFT JOIN sys.default_constraints d ON d.object_id=c.default_object_id
        LEFT JOIN sys.computed_columns k ON k.object_id=c.object_id AND k.column_id=c.column_id
        WHERE c.object_id=
        """ + Id + " ORDER BY c.column_id";
    private const string Parameters = """
        SELECT p.name,t.name,p.max_length,p.precision,p.scale,p.is_output
        FROM sys.parameters p JOIN sys.types t ON t.user_type_id=p.user_type_id WHERE p.object_id=
        """ + Id + " ORDER BY p.parameter_id";
    private const string Constraints = """
        SELECT k.name,k.type_desc,COALESCE(c.definition,''),COALESCE(rs.name,''),COALESCE(ro.name,'')
        FROM sys.objects k LEFT JOIN sys.check_constraints c ON c.object_id=k.object_id
        LEFT JOIN sys.foreign_keys f ON f.object_id=k.object_id
        LEFT JOIN sys.objects ro ON ro.object_id=f.referenced_object_id LEFT JOIN sys.schemas rs ON rs.schema_id=ro.schema_id
        WHERE k.type IN ('PK','UQ','F','C','D') AND k.parent_object_id=
        """ + Id + " ORDER BY k.name";
    private const string Indexes = """
        SELECT i.name,i.type_desc,i.is_unique,i.is_primary_key,COALESCE(c.name,''),ic.key_ordinal,ic.is_included_column
        FROM sys.indexes i LEFT JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
        LEFT JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
        WHERE i.index_id>0 AND i.object_id=
        """ + Id + " ORDER BY i.index_id,ic.index_column_id";
    private const string Dependencies = """
        SELECT COALESCE(rs.name,d.referenced_schema_name),d.referenced_entity_name,
            d.referenced_server_name,d.referenced_database_name,d.referenced_id,d.is_ambiguous,
            COL_NAME(d.referenced_id,d.referenced_minor_id)
        FROM sys.sql_expression_dependencies d
        LEFT JOIN sys.objects ro ON ro.object_id=d.referenced_id LEFT JOIN sys.schemas rs ON rs.schema_id=ro.schema_id
        WHERE d.referencing_id=
        """ + Id;

    public Task<IReadOnlyList<TechnicalEntry>> DiscoverAsync(TechnicalProfile p, CancellationToken token) =>
        reader.ReadAsync<IReadOnlyList<TechnicalEntry>>(p, async s =>
        {
            var result = new List<TechnicalEntry>();
            foreach (var (scope, name) in ApprovedNames(p))
            {
                foreach (var row in await s.Rows(Scope, ("@scope", scope), ("@name", name)))
                {
                    if (TechnicalEvidence.Allowed(p, row[0], row[1], row[2]))
                        result.Add(new(TechnicalEvidence.Hash(string.Join("\0", row.Take(3))), row[1], row[0], row[2]));
                }
            }
            return result.Distinct().ToArray();
        }, token);

    internal static IEnumerable<(string Scope, string Name)> ApprovedNames(TechnicalProfile p) =>
        p.Scopes.SelectMany(scope => p.Objects.Where(value => value.StartsWith(scope + ".", StringComparison.Ordinal))
            .Select(value => (scope, value[(scope.Length + 1)..].Split(':', 2)[0]))).Distinct().Take(TechnicalEvidence.MaxEntries);

    public Task<ProviderEvidence> InspectAsync(TechnicalProfile p, TechnicalEntry entry, string? revision, CancellationToken token)
    {
        if (revision is not null || !TechnicalEvidence.Allowed(p, entry.Scope, entry.Name, entry.Kind))
            throw new UnauthorizedAccessException("Object is outside the approved catalog.");
        return reader.ReadAsync(p, async s =>
        {
            var args = new[] { ("@scope", entry.Scope), ("@name", entry.Name), ("@kind", entry.Kind) };
            var identity = (await s.Rows(Scope, args[..2])).SingleOrDefault(x => x[2] == entry.Kind)
                ?? throw new InvalidDataException("Catalog object unavailable.");
            var definition = (await s.Rows("SELECT definition FROM sys.sql_modules WHERE object_id=" + Id, args)).SingleOrDefault()?[0];
            var properties = new List<TechnicalProperty> { new("Object", "Created", identity[4]) };
            var references = new List<TechnicalReference>();
            foreach (var c in await s.Rows(Columns, args))
                properties.Add(new("Column", c[0], $"{c[1]} length={c[2]} precision={c[3]} scale={c[4]} nullable={c[5]} identity={c[6]} computed={c[7]} default={c[8]} expression={c[9]}"));
            foreach (var a in await s.Rows(Parameters, args))
                properties.Add(new("Parameter", a[0], $"{a[1]} length={a[2]} precision={a[3]} scale={a[4]} output={a[5]}"));
            foreach (var c in await s.Rows(Constraints, args))
            {
                properties.Add(new("Constraint", c[0], c[1] + " " + c[2]));
                if (c[4].Length > 0) references.Add(new(c[3], c[4], "Foreign key", Resolution.Catalog, c[0]));
            }
            foreach (var i in await s.Rows(Indexes, args))
                properties.Add(new("Index", i[0] + " " + i[3], $"{i[1]} unique={i[2]} column={i[4]} ordinal={i[5]} included={i[6]}"));
            var limitations = Limitations.ToList();
            if (string.IsNullOrEmpty(definition)) limitations.Add("Source text is unavailable for this object or object type.");
            else references.AddRange(SqlReferences.Parse(definition));
            try
            {
                foreach (var d in await s.Rows(Dependencies, args))
                {
                    var external = string.Join(".", d.Skip(2).Take(2).Where(x => x.Length > 0));
                    var resolution = external.Length > 0 ? Resolution.External : d[4].Length > 0 && d[5] != "True" ? Resolution.Catalog : Resolution.Unresolved;
                    references.Add(new(d[0], d[1], "SQL dependency", resolution,
                        d[6].Length == 0 ? "sys.sql_expression_dependencies" : "sys.sql_expression_dependencies column " + d[6], external));
                }
            }
            catch (SqlException e) when (e.Number is 229 or 297)
            {
                limitations.Add("Catalog dependencies were unavailable with this identity. Parsed source references may still be present.");
            }
            if (entry.Kind == "SYNONYM")
            {
                var synonym = (await s.Rows("SELECT base_object_name FROM sys.synonyms WHERE object_id=" + Id, args)).SingleOrDefault()?[0];
                if (!string.IsNullOrEmpty(synonym)) references.AddRange(SqlReferences.Parse("SELECT * FROM " + synonym));
            }
            DateTimeOffset? modified = DateTimeOffset.TryParse(identity[3], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;
            return new ProviderEvidence(identity[3], string.IsNullOrEmpty(definition) ? null : definition, modified,
                properties, references.Distinct().ToArray(), limitations.ToArray());
        }, token);
    }
}
