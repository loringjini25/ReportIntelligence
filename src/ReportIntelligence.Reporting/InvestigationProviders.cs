using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ReportIntelligence.Core;

namespace ReportIntelligence.Reporting;

public interface IReportingProvider
{
    string Name { get; }
    bool Accepts(ReportFormat format);
    IReadOnlyList<ProviderCapability> Capabilities { get; }
    Task<InspectionResult> InspectAsync(ReportInput input, CancellationToken token);
}

public static class ProviderCapabilities
{
    public static IReadOnlyList<ProviderCapability> Static(params InspectionOperation[] operations) =>
        Enum.GetValues<InspectionOperation>().Select(x => new ProviderCapability(x, operations.Contains(x),
            operations.Contains(x) ? "Read-only evidence inspection" : "Unsupported; no execution or source mutation is available.")).ToArray();
}

public sealed record ApprovedRoot(string Id, string Path, bool AllowNetwork = false);

// Constructed only after a source grant and an operator-configured root have been checked.
public sealed class ReportInput
{
    public const int MaxFiles = 1024;
    public const long MaxTotalBytes = 32 * 1024 * 1024;
    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".pbix", ".pbip", ".pbir", ".pbism", ".tmdl", ".bim", ".rdl", ".rsd", ".rds", ".rptproj", ".json" };
    private readonly string root;
    private readonly Dictionary<string, byte[]> read = new(StringComparer.OrdinalIgnoreCase);
    public string Entry { get; }
    public ReportFormat Format { get; }
    public string? DefinitionImport { get; init; }
    public string? DesktopConnectionId { get; init; }
    public string? ReportId { get; init; }

    public ReportInput(ApprovedRoot approved, string relative, ReportFormat format)
    {
        if (!Path.IsPathFullyQualified(approved.Path)) throw new UnauthorizedAccessException("Approved roots must be absolute server paths.");
        root = Path.GetFullPath(approved.Path);
        if ((!approved.AllowNetwork && root.StartsWith("\\\\", StringComparison.Ordinal)) || !Path.IsPathFullyQualified(root))
            throw new UnauthorizedAccessException("The source root is not approved.");
        Entry = Resolve(relative);
        Format = format;
    }

    public string Resolve(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.StartsWith('\\') || relative.StartsWith('/')
            || relative.Split('/', '\\').Any(x => x == "..") || relative.Contains(':'))
            throw new UnauthorizedAccessException("Only source-relative references are permitted.");
        relative = relative.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Reference leaves the approved root.");
        CheckLinks(full);
        return full;
    }

    private static void CheckLinks(string full)
    {
        for (var current = full; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("Symbolic links and reparse points are prohibited.");
    }

    public string Relative(string full) => Path.GetRelativePath(root, full).Replace('\\', '/');
    public string Reference(string from, string reference)
    {
        if (Path.IsPathRooted(reference) || reference.StartsWith('\\') || reference.StartsWith('/') || reference.Contains(':')) throw new UnauthorizedAccessException("External file reference prohibited.");
        reference = reference.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        return Resolve(Relative(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(from)!, reference))));
    }
    public IReadOnlyList<string> Files(string directory, bool recursive = true)
    {
        directory = Resolve(Relative(directory));
        var files = new List<string>();
        var pending = new Stack<(string Path, int Depth)>(); pending.Push((directory, 0));
        var count = 0;
        while (pending.TryPop(out var item))
        {
            if (item.Depth > 24) throw new InvalidDataException("Directory depth exceeds the discovery limit.");
            foreach (var entry in Directory.EnumerateFileSystemEntries(item.Path).Order(StringComparer.Ordinal))
            {
                if (++count > MaxFiles * 4) throw new InvalidDataException("Discovery entry limit exceeded.");
                CheckLinks(entry);
                if (Directory.Exists(entry)) { if (recursive && !new[] { ".git", ".pbi", "bin", "obj" }.Contains(Path.GetFileName(entry))) pending.Push((entry, item.Depth + 1)); }
                else if (Extensions.Contains(Path.GetExtension(entry)))
                {
                    files.Add(entry);
                    if (files.Count > MaxFiles) throw new InvalidDataException("Discovery file limit exceeded.");
                }
            }
        }
        return files.Order(StringComparer.Ordinal).ToArray();
    }

    public byte[] Read(string full)
    {
        full = Resolve(Relative(full));
        if (read.TryGetValue(full, out var cached)) return cached;
        if (!Extensions.Contains(Path.GetExtension(full))) throw new InvalidDataException("Unsupported definition extension.");
        var bytes = ReportFiles.ReadDefinition(full);
        if (read.Count >= MaxFiles || read.Values.Sum(x => (long)x.Length) + bytes.Length > MaxTotalBytes)
            throw new InvalidDataException("Inspection budget exceeded.");
        read.Add(full, bytes);
        return bytes;
    }
    public string Text(string full) => new UTF8Encoding(false, true).GetString(Read(full));
    public JsonDocument Json(string full) => JsonDocument.Parse(Read(full), new JsonDocumentOptions { MaxDepth = 64 });
    public string Hash()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in read.OrderBy(x => Relative(x.Key), StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Relative(file.Key) + "\0"));
            hash.AppendData(SHA256.HashData(file.Value));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    public void HashBinary(string full)
    {
        full = Resolve(Relative(full));
        using var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > 512L * 1024 * 1024) throw new InvalidDataException("PBIX exceeds the 512 MiB limit.");
        read[full] = SHA256.HashData(file);
    }
    public void IncludeImportedFingerprint(string fingerprint) => read[Entry + ".definition-import"] = Encoding.UTF8.GetBytes(fingerprint);
}

public static partial class EvidenceSafety
{
    public static XDocument Xml(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = ReportFiles.MaximumDefinitionBytes };
        using (var preflight = XmlReader.Create(stream, settings))
        {
            var nodes = 0;
            while (preflight.Read())
                if (preflight.Depth > 64 || ++nodes > 40_000) throw new InvalidDataException("XML structure budget exceeded.");
        }
        stream.Position = 0;
        using var reader = XmlReader.Create(stream, settings);
        return XDocument.Load(reader, LoadOptions.SetLineInfo);
    }
    public static string Mask(string text) => Secrets().Replace(Connection().Replace(text, "$1[REDACTED]"), "$1[REDACTED]");
    [GeneratedRegex("(?i)((?:password|pwd|user id|uid|access_token|client_secret)[\"']?\\s*[=:]\\s*[\"']?)[^;\\r\\n\"<]+", RegexOptions.NonBacktracking)]
    private static partial Regex Secrets();
    [GeneratedRegex("(?is)([\"']?(?:connectionString|ConnectString)[\"']?\\s*[:=]\\s*[\"']?)[^\"'<>\\r\\n]+", RegexOptions.NonBacktracking)]
    private static partial Regex Connection();
    public static string Id(string kind, string source, string location) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(kind + "\0" + source + "\0" + location)))[..32];
}

public sealed class InspectionBuilder(string provider, IReadOnlyList<ProviderCapability> capabilities)
{
    public List<ReportComponent> Components { get; } = [];
    public List<ReportDependency> Dependencies { get; } = [];
    public List<InspectionFinding> Findings { get; } = [];
    public List<string> Limitations { get; } = ["Static evidence is untrusted data. No report, query, embedded code or rendering was executed."];
    public HashSet<string> CompleteKinds { get; } = new(StringComparer.Ordinal);
    public ReportComponent Add(string kind, string name, string definition, string language, string source, string location,
        string? parent = null, string ownership = "Report")
    {
        if (Components.Count >= 10_000 || definition.Length > ReportFiles.MaximumDefinitionBytes)
            throw new InvalidDataException("Component budget exceeded.");
        var item = new ReportComponent(EvidenceSafety.Id(kind, source, location), kind, name, parent,
            EvidenceSafety.Mask(definition), language, source, location, ownership);
        Components.Add(item); return item;
    }
    public void Finding(string component, string evidence, string description, decimal confidence = 1m, string severity = "Warning") =>
        Findings.Add(new(severity, component, evidence, description, confidence, "Static", "Runtime behavior was not verified.", "Inspect the referenced component and confirm in an authorized test environment."));
    public InspectionResult Build(string schema, bool definition = true, bool live = false) => new(provider, schema,
        Components.ToArray(), Dependencies.ToArray(), Findings.ToArray(), capabilities, Limitations.ToArray(), CompleteKinds.Order().ToArray(), live, definition);
}
