using System.Text.Json;
using System.Text.Json.Serialization;
using ReportIntelligence.Core;

namespace ReportIntelligence.AI;

public static partial class RecommendationContract
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 24,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static JsonElement Schema { get; } = JsonSerializer.SerializeToElement(Shape(typeof(ModelRecommendation)), Json);

    private static object Shape(Type type)
    {
        if (type == typeof(string)) return new { type = "string" };
        if (type == typeof(int)) return new { type = "integer" };
        if (type == typeof(decimal)) return new { type = "number" };
        if (type.IsEnum) return new { type = "string", @enum = Enum.GetNames(type) };
        if (type.IsArray) return new { type = "array", items = Shape(type.GetElementType()!) };
        var fields = type.GetProperties().ToDictionary(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name), p => Shape(p.PropertyType));
        return new { type = "object", properties = fields, required = fields.Keys, additionalProperties = false };
    }

    public static InvestigationSummary Validate(string json, IReadOnlyList<AiEvidence> evidence, AiScope scope,
        string? selectedComponent, IReadOnlyList<ClarificationRequirement> required)
    {
        if (json.Length > 40000 || AiProcessingPolicy.ContainsCredential(json) || AiProcessingPolicy.LooksLikeInstruction(json))
            throw new InvalidDataException("Structured response exceeds policy.");
        var value = JsonSerializer.Deserialize<ModelRecommendation>(json, Json) ?? throw new InvalidDataException("Missing structured response.");
        Text(value.Summary, 1600);
        var allowed = evidence.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var findings = new Dictionary<string, TechnicalFinding>(StringComparer.Ordinal);
        foreach (var item in Items(value.Findings, 12))
        {
            if (item is null) throw new InvalidDataException("Invalid finding.");
            Text(item.Id, 30); Text(item.Description, 1400); Cite(item.EvidenceIds);
            if (!Enum.IsDefined(item.Status) || item.Confidence is < 0 or > 1 || !findings.TryAdd(item.Id, item))
                throw new InvalidDataException("Invalid finding identity or confidence.");
            if (item.Status is FindingStatus.ConfirmedSourceObservation or FindingStatus.SupportedStaticFinding &&
                !item.EvidenceIds.Any(id => allowed[id].Kind is EvidenceKind.ReportComponent or EvidenceKind.DatabaseObject or EvidenceKind.RepositoryFile or EvidenceKind.ReportComparison))
                throw new InvalidDataException("Source observations require source evidence.");
        }

        foreach (var item in Items(value.RootCauses, 8))
        {
            if (item is null || !findings.ContainsKey(item.FindingId ?? "")) throw new InvalidDataException("Unlinked cause.");
            Text(item.Explanation, 1000); Cite(item.EvidenceIds);
        }

        var clarifications = Items(value.Clarifications, 8);
        foreach (var item in clarifications) { Text(item?.Question, 500); Cite(item!.EvidenceIds); }
        foreach (var item in Items(value.Risks, 12)) { Text(item?.Description, 500); Cite(item!.EvidenceIds); }
        foreach (var item in Items(value.Validation, 16))
        {
            Text(item?.Description, 500); Text(item!.ExpectedResult, 600); Cite(item.EvidenceIds);
        }
        foreach (var item in Items(value.Checklist, 12)) Text(item, 400);
        var proposals = new List<ProposedModification>();
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in Items(value.Changes, 5))
        {
            if (change is null || !allowed.TryGetValue(change.TargetEvidenceId ?? "", out var target) || !target.Complete
                || !targets.Add(target.Id) || !Editable(target, scope, selectedComponent)
                || !findings.TryGetValue(change.FindingId ?? "", out var finding) || !finding.EvidenceIds.Contains(target.Id)
                || !allowed.TryGetValue(change.RequirementEvidenceId ?? "", out var rule)
                || rule.Kind is not (EvidenceKind.BusinessRule or EvidenceKind.Request or EvidenceKind.TeamsMessage)
                || change.Priority is < 1 or > 5)
                throw new InvalidDataException("Proposal cites an unavailable, unrelated or out-of-scope target.");
            Text(change.Replacement, 4000); Text(change.Explanation, 1000);
            if (change.Replacement == target.Content || ExecutableInstruction().IsMatch(change.Replacement))
                throw new InvalidDataException("Proposal is unchanged or contains an unsupported execution instruction.");
            foreach (var id in Items(change.DependencyEvidenceIds, 12))
                if (id is null || !allowed.TryGetValue(id, out var link) || link.Kind is not (EvidenceKind.Dependency or EvidenceKind.Impact))
                    throw new InvalidDataException("Proposal has a non-dependency citation.");
            foreach (var item in Items(change.ValidationDescriptions, 12)) Text(item, 400);
            if (change.ValidationDescriptions.Length == 0) throw new InvalidDataException("Validation instructions are required.");
            proposals.Add(new("Change-" + (proposals.Count + 1), target.Id, finding.Id, rule.Id, target.Content, change.Replacement,
                change.Explanation, change.DependencyEvidenceIds, change.ValidationDescriptions, change.Priority, target.Name,
                target.SourceReference is { } file ? file + "#" + target.Location : target.Location,
                target.Snapshot, target.Fingerprint, target.Language));
        }
        return new(value.Summary, value.Findings, value.RootCauses, required.Count > 0 || clarifications.Length > 0 ? [] : proposals.ToArray(),
            value.Risks, value.Validation, required.Concat(clarifications).Take(12).ToArray(), value.Checklist);

        void Cite(string[]? ids)
        {
            if (Items(ids, 12).Length == 0 || ids!.Any(id => id is null || !allowed.ContainsKey(id)))
                throw new InvalidDataException("Unknown or missing evidence citation.");
        }
    }

    public static bool Editable(AiEvidence evidence, AiScope scope, string? component)
    {
        if (evidence.Kind is not (EvidenceKind.ReportComponent or EvidenceKind.DatabaseObject or EvidenceKind.RepositoryFile) ||
            evidence.Language is not ("dax" or "m" or "vb" or "sql" or "plsql" or "xml" or "tmdl" or "json" or "csharp"))
            return false;
        return scope switch
        {
            AiScope.Complete => true,
            AiScope.Dax => evidence.Language == "dax",
            AiScope.PowerQuery => evidence.Language == "m",
            AiScope.SsrsExpression => evidence.Language == "vb",
            AiScope.Sql => evidence.Language is "sql" or "plsql",
            AiScope.Layout => evidence.Language is "xml" or "json",
            AiScope.SelectedComponents => component?.Split(',').Contains(evidence.ResourceId, StringComparer.Ordinal) == true,
            _ => false
        };
    }

    private static T[] Items<T>(T[]? items, int limit) => items is not null && items.Length <= limit
        ? items : throw new InvalidDataException("Missing or excessive structured results.");
    private static void Text(string? value, int limit)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > limit || AiProcessingPolicy.LooksLikeInstruction(value)
            || AiProcessingPolicy.ContainsCredential(value)) throw new InvalidDataException("Invalid or sensitive response field.");
    }
    [System.Text.RegularExpressions.GeneratedRegex(@"(?im)^\s*(?:powershell(?:\.exe)?\s|cmd(?:\.exe)?\s|bash\s|curl\s|wget\s|ssh\s|git\s+(?:push|checkout|commit)\b|svn\s+(?:commit|update)\b)|\b(?:xp_cmdshell|OPENROWSET|OPENQUERY)\s*\(",
        System.Text.RegularExpressions.RegexOptions.NonBacktracking)]
    private static partial System.Text.RegularExpressions.Regex ExecutableInstruction();
}
