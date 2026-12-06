using ReportIntelligence.Core;

namespace ReportIntelligence.AI;

public sealed class AiProfile
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public Guid TenantId { get; init; }
    public AiProviderKind Kind { get; init; }
    public string Model { get; init; } = "";
    public string? Origin { get; init; }
    public string? SecretVariable { get; init; }
    public string Authentication { get; init; } = "ApiKey";
    public bool Enabled { get; init; }
    public bool NativeSchema { get; init; }
    public bool ApproveOrganizationalProcessing { get; init; }
    public DataClassification[] Classifications { get; init; } = [DataClassification.Synthetic];
    public EvidenceKind[] EvidenceKinds { get; init; } = Enum.GetValues<EvidenceKind>();
    public string[] Categories { get; init; } = [];
    public int InputLimit { get; init; } = 24000;
    public int OutputLimit { get; init; } = 3000;
    public int Seconds { get; init; } = 25;
    public int Retries { get; init; } = 1;
    public decimal? InputPerMillion { get; init; }
    public decimal? OutputPerMillion { get; init; }
    public decimal? MaxRunCost { get; init; }
    public decimal? DailyBudget { get; init; }
    public string? Currency { get; init; }
    public bool Local => Kind is AiProviderKind.Deterministic or AiProviderKind.Mock or AiProviderKind.Ollama;
}

public sealed class AiAutomaticRule
{
    public Guid TenantId { get; init; }
    public Guid ObjectId { get; init; }
    public Guid ConversationId { get; init; }
    public string ReportId { get; init; } = "";
    public ReportFormat Format { get; init; }
    public string Category { get; init; } = "";
    public int MaximumPriority { get; init; } = 1;
    public string Environment { get; init; } = "";
    public string Provider { get; init; } = "";
    public DataClassification Classification { get; init; } = DataClassification.Restricted;
}

public sealed class AiOptions
{
    public AiProfile[] Profiles { get; set; } = [];
    public Dictionary<AiStage, string> Routes { get; init; } = [];
    public Dictionary<string, DataClassification> SourceClassifications { get; init; } = new(StringComparer.Ordinal);
    public bool AutomaticEnabled { get; init; }
    public AiAutomaticRule[] AutomaticRules { get; init; } = [];
    public int MaxToolCalls { get; init; } = 36;
    public int MaxModelCalls { get; init; } = 5;
    public int MaxConcurrentRuns { get; init; } = 1;
    public int MaxRunSeconds { get; init; } = 120;
    public int MaxEvidenceCharacters { get; init; } = 22000;
    public int PollSeconds { get; init; } = 3;
}

public sealed record AiInvocation(AiStage Stage, string TrustedInstruction, string EvidenceJson, IReadOnlyList<AiEvidence> Evidence,
    int OutputLimit, DateOnly? EffectiveDate = null);
public sealed record AiProviderResponse(string Json, int? InputTokens, int? OutputTokens);
public interface IAiProvider
{
    bool Supports(AiProviderKind kind);
    AiProviderStatus Describe(AiProfile profile, bool enabled);
    Task<bool?> ProbeAsync(AiProfile profile, CancellationToken token);
    Task<AiProviderResponse> ExecuteAsync(AiProfile profile, AiInvocation request, CancellationToken token);
}
public sealed class AiProviderException(string reason, bool transient = false) : Exception(reason)
{
    public bool Transient { get; } = transient;
}
