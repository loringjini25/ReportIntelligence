using System.Security.Cryptography;
using System.Text;
using ReportIntelligence.Core;

namespace ReportIntelligence.Reporting;

public sealed class TechnicalProfile
{
    public string Id { get; init; } = "";
    public TechnicalKind Kind { get; init; }
    public Guid TenantId { get; init; }
    public string Environment { get; init; } = "";
    public string Endpoint { get; init; } = "";
    public string Catalog { get; init; } = "";
    public string Authentication { get; init; } = "";
    public string? User { get; init; }
    public string? SecretVariable { get; init; }
    public string? CertificateHost { get; init; }
    public string Revision { get; init; } = "";
    public string[] Scopes { get; init; } = [];
    public string[] Objects { get; init; } = [];
    public string[] Extensions { get; init; } = [];
    public string? Executable { get; init; }
    public string? ClientConfigDirectory { get; init; }
    public bool Enabled { get; init; }
    public int TimeoutSeconds { get; init; } = 15;
    public ValidationProfile? Validation { get; init; }

    public bool IsRepository => Kind is not (TechnicalKind.SqlServer or TechnicalKind.Oracle or TechnicalKind.SyntheticDatabase);
    public string Secret() => SecretVariable is { Length: > 0 } variable && System.Environment.GetEnvironmentVariable(variable) is { Length: > 0 } secret
        ? secret : throw new InvalidDataException("The configured credential is unavailable.");
}

public sealed record TechnicalEntry(string Key, string Name, string Scope, string Kind);
public sealed record ProviderEvidence(string Revision, string? Definition, DateTimeOffset? Modified,
    IReadOnlyList<TechnicalProperty> Properties, IReadOnlyList<TechnicalReference> References, string[] Limitations);

public interface ITechnicalProvider
{
    bool Supports(TechnicalKind kind);
    string[] Capabilities { get; }
    string[] Limitations { get; }
    Task<IReadOnlyList<TechnicalEntry>> DiscoverAsync(TechnicalProfile profile, CancellationToken token);
    Task<ProviderEvidence> InspectAsync(TechnicalProfile profile, TechnicalEntry entry, string? revision, CancellationToken token);
}

public interface IDatabaseInvestigationProvider : ITechnicalProvider { }
public interface IRepositoryInvestigationProvider : ITechnicalProvider { }

public static class TechnicalEvidence
{
    public const int MaxEntries = 500;
    public const int MaxDefinition = 256 * 1024;
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string Limit(string value, int size) => value.Length <= size ? value : value[..size];
    public static bool Allowed(TechnicalProfile profile, string schema, string name, string kind) =>
        profile.Scopes.Contains(schema, StringComparer.Ordinal) &&
        (profile.Objects.Contains(schema + "." + name, StringComparer.Ordinal)
        || profile.Objects.Contains(schema + "." + name + ":" + kind, StringComparer.Ordinal));
    public static string Mask(string value)
    {
        var masked = EvidenceSafety.Mask(value);
        masked = System.Text.RegularExpressions.Regex.Replace(masked,
            """(?ix) ((?:password|token|secret|api[_-]?key|connectionString)\s*["']?\s*[:=]\s*) (?: "[^"\r\n]*" | '[^'\r\n]*' | [^,\s;<>]+ )""",
            "$1[REDACTED]", System.Text.RegularExpressions.RegexOptions.NonBacktracking);
        masked = System.Text.RegularExpressions.Regex.Replace(masked,
            """(?ix) (<(?:password|accessToken|clientSecret|apiKey|connectionString)\b[^>]*>) [^<]+""",
            "$1[REDACTED]", System.Text.RegularExpressions.RegexOptions.NonBacktracking);
        return System.Text.RegularExpressions.Regex.Replace(masked,
            """(?ix) ((?:key|name)\s*=\s*["'][^"']*(?:password|token|secret|api[_-]?key)[^"']*["'][^<>]{0,512}\bvalue\s*=\s*) (?: "[^"]*" | '[^']*' )""",
            "$1\"[REDACTED]\"", System.Text.RegularExpressions.RegexOptions.NonBacktracking);
    }

    public static bool AllowsFile(TechnicalProfile profile, string path)
    {
        var extension = Path.GetExtension(path);
        return (profile.Extensions.Length == 0 || profile.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            && profile.Scopes.Any(scope => path == scope || path.StartsWith(scope + "/", StringComparison.Ordinal));
    }
}
