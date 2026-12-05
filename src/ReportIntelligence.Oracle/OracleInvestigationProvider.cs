using System.Data.Common;
using System.Globalization;
using Oracle.ManagedDataAccess.Client;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.Oracle;

public sealed class OracleInvestigationProvider : IDatabaseInvestigationProvider
{
    private readonly CatalogReader reader;
    public OracleInvestigationProvider() : this(CreateConnection) { }
    public OracleInvestigationProvider(Func<TechnicalProfile, DbConnection> create) => reader = new(create);
    public bool Supports(TechnicalKind kind) => kind == TechnicalKind.Oracle;
    public string[] Capabilities => ["Approved object discovery", "Columns, keys and indexes", "PL/SQL source", "Package members and arguments", "Catalog dependencies", "Snapshots"];
    public string[] Limitations => ["ALL_* catalog visibility depends on the approved identity.",
        "Wrapped, inaccessible and missing package bodies cannot be reconstructed.", "Database links are recorded and never followed.",
        "Runtime business queries are disabled."];

    private static DbConnection CreateConnection(TechnicalProfile profile)
    {
        if (profile.Authentication != "OraclePassword" || string.IsNullOrWhiteSpace(profile.User))
            throw new InvalidDataException("Configure an approved Oracle identity.");
        var options = new OracleConnectionStringBuilder
        {
            DataSource = profile.Endpoint, UserID = profile.User, Password = profile.Secret(),
            PersistSecurityInfo = false, Pooling = false, ConnectionTimeout = Math.Clamp(profile.TimeoutSeconds, 1, 60)
        };
        return new OracleConnection(options.ConnectionString) { BindByName = true };
    }

    private const string Objects = """
        SELECT owner, object_name, object_type, status, TO_CHAR(last_ddl_time,'YYYY-MM-DD"T"HH24:MI:SS'),
          TO_CHAR(created,'YYYY-MM-DD"T"HH24:MI:SS')
        FROM ALL_OBJECTS WHERE owner=:scope AND object_name=:name AND subobject_name IS NULL
          AND object_type IN ('TABLE','VIEW','PROCEDURE','FUNCTION','PACKAGE','PACKAGE BODY','SYNONYM','TRIGGER','TYPE','TYPE BODY','MATERIALIZED VIEW')
        ORDER BY object_type
        """;

    public Task<IReadOnlyList<TechnicalEntry>> DiscoverAsync(TechnicalProfile p, CancellationToken token) =>
        reader.ReadAsync<IReadOnlyList<TechnicalEntry>>(p, async s =>
        {
            var result = new List<TechnicalEntry>();
            foreach (var scope in p.Scopes)
            foreach (var allowed in p.Objects.Where(x => x.StartsWith(scope + ".", StringComparison.Ordinal)).Take(TechnicalEvidence.MaxEntries))
            {
                var name = allowed[(scope.Length + 1)..].Split(':', 2)[0];
                foreach (var row in await s.Rows(Objects, ("scope", scope), ("name", name)))
                {
                    if (TechnicalEvidence.Allowed(p, row[0], row[1], row[2]))
                        result.Add(new(TechnicalEvidence.Hash(string.Join("\0", row.Take(3))), row[1], row[0], row[2]));
                }
            }
            return result.Distinct().Take(TechnicalEvidence.MaxEntries).ToArray();
        }, token);

    public Task<ProviderEvidence> InspectAsync(TechnicalProfile p, TechnicalEntry entry, string? revision, CancellationToken token)
    {
        if (revision is not null || !TechnicalEvidence.Allowed(p, entry.Scope, entry.Name, entry.Kind))
            throw new UnauthorizedAccessException("Oracle object is outside the approved catalog.");
        return reader.ReadAsync(p, async s =>
        {
            var id = new[] { ("scope", entry.Scope), ("name", entry.Name) };
            var typed = id.Append(("kind", entry.Kind)).ToArray();
            var row = (await s.Rows(Objects, id)).SingleOrDefault(x => x[2] == entry.Kind)
                ?? throw new InvalidDataException("Catalog object unavailable.");
            var props = new List<TechnicalProperty> { new("Object", "Status", row[3]), new("Object", "Created", row[5]) };
            var refs = new List<TechnicalReference>();
            var limits = Limitations.ToList();
            string? definition = null;
            if (entry.Kind is "VIEW")
            {
                var result = await s.Rows("""
                    SELECT text FROM ALL_VIEWS WHERE owner=:scope AND view_name=:name AND text_length<=262144
                    """, id);
                definition = result.SingleOrDefault()?[0];
            }
            else if (entry.Kind is not ("TABLE" or "SYNONYM" or "MATERIALIZED VIEW"))
            {
                var source = await s.Rows("SELECT text FROM ALL_SOURCE WHERE owner=:scope AND name=:name AND type=:kind ORDER BY line", typed);
                definition = string.Concat(source.Select(x => x[0]));
                if (System.Text.RegularExpressions.Regex.IsMatch(definition, @"(?im)^\s*(?:package(?:\s+body)?|procedure|function|type(?:\s+body)?)\b[^\r\n]*\bwrapped\s*$"))
                {
                    limits.Add("Oracle returned wrapped source.");
                    definition = null;
                }
            }
            if (entry.Kind is "TABLE" or "VIEW" or "MATERIALIZED VIEW")
            {
                foreach (var c in await s.Rows("""
                    SELECT column_name,data_type,data_length,data_precision,data_scale,nullable,identity_column,virtual_column
                    FROM ALL_TAB_COLUMNS WHERE owner=:scope AND table_name=:name ORDER BY column_id
                    """, id))
                    props.Add(new("Column", c[0], $"{c[1]} length={c[2]} precision={c[3]} scale={c[4]} nullable={c[5]} identity={c[6]} virtual={c[7]}"));
                foreach (var c in await s.Rows("""
                    SELECT c.constraint_name,c.constraint_type,k.column_name,c.status,r.owner,r.table_name
                    FROM ALL_CONSTRAINTS c LEFT JOIN ALL_CONS_COLUMNS k ON k.owner=c.owner AND k.constraint_name=c.constraint_name
                    LEFT JOIN ALL_CONSTRAINTS r ON r.owner=c.r_owner AND r.constraint_name=c.r_constraint_name
                    WHERE c.owner=:scope AND c.table_name=:name ORDER BY c.constraint_name,k.position
                    """, id))
                {
                    props.Add(new("Constraint", c[0] + " " + c[2], c[1] + " " + c[3]));
                    if (c[5].Length > 0) refs.Add(new(c[4], c[5], "Foreign key", Resolution.Catalog, c[0]));
                }
                foreach (var i in await s.Rows("""
                    SELECT i.index_name,i.index_type,i.uniqueness,k.column_name,k.column_position
                    FROM ALL_INDEXES i JOIN ALL_IND_COLUMNS k ON k.index_owner=i.owner AND k.index_name=i.index_name
                    WHERE i.table_owner=:scope AND i.table_name=:name ORDER BY i.index_name,k.column_position
                    """, id))
                    props.Add(new("Index", i[0] + " " + i[4], $"{i[1]} {i[2]} column={i[3]}"));
            }
            if (entry.Kind is "PACKAGE" or "PACKAGE BODY")
            {
                foreach (var m in await s.Rows("""
                    SELECT procedure_name,subprogram_id,overload FROM ALL_PROCEDURES
                    WHERE owner=:scope AND object_name=:name AND procedure_name IS NOT NULL ORDER BY subprogram_id
                    """, id))
                    props.Add(new("Package member", m[0] + " [" + m[1] + "]", "Overload " + m[2]));
                if (entry.Kind == "PACKAGE BODY") limits.Add("Arguments and public members are cataloged under the package specification. Private member coverage is incomplete.");
            }
            if (entry.Kind is "PROCEDURE" or "FUNCTION" or "PACKAGE" or "PACKAGE BODY")
            {
                var condition = entry.Kind.StartsWith("PACKAGE", StringComparison.Ordinal) ? "package_name=:name" : "package_name IS NULL AND object_name=:name";
                foreach (var a in await s.Rows("""
                    SELECT object_name,subprogram_id,position,argument_name,data_type,in_out,type_owner,type_name
                    FROM ALL_ARGUMENTS WHERE owner=:scope AND
                    """ + " " + condition + " ORDER BY subprogram_id,sequence", id))
                    props.Add(new("Parameter", $"{a[0]}[{a[1]}].{a[2]} {a[3]}", $"{a[4]} {a[5]} {a[6]}.{a[7]}".Trim()));
            }
            if (entry.Kind is "SYNONYM")
                foreach (var x in await s.Rows("""
                    SELECT table_owner,table_name,db_link FROM ALL_SYNONYMS WHERE owner=:scope AND synonym_name=:name
                    """, id))
                    refs.Add(new(x[0], x[1], "Synonym target", x[2].Length == 0 ? Resolution.Catalog : Resolution.External, "ALL_SYNONYMS", x[2]));
            foreach (var d in await s.Rows("""
                SELECT referenced_owner,referenced_name,referenced_type,referenced_link_name
                FROM ALL_DEPENDENCIES WHERE owner=:scope AND name=:name AND type=:kind
                """, typed))
                refs.Add(new(d[0], d[1], d[2], d[3].Length == 0 ? Resolution.Catalog : Resolution.External, "ALL_DEPENDENCIES", d[3]));
            if (!string.IsNullOrEmpty(definition) && System.Text.RegularExpressions.Regex.IsMatch(definition, @"(?i)\bEXECUTE\s+IMMEDIATE\b"))
                refs.Add(new(null, "Dynamic PL/SQL", "Dynamic execution", Resolution.Dynamic, "Source contains EXECUTE IMMEDIATE"));
            if (string.IsNullOrEmpty(definition)) limits.Add("Definition text is unavailable for this object or object type.");
            if (definition?.Length > TechnicalEvidence.MaxDefinition) throw new InvalidDataException("Oracle source exceeds the definition limit.");
            DateTimeOffset? modified = DateTimeOffset.TryParse(row[4], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;
            return new ProviderEvidence(row[4], string.IsNullOrEmpty(definition) ? null : definition, modified, props, refs.Distinct().ToArray(), limits.ToArray());
        }, token);
    }
}
