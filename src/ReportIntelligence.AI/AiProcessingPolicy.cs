using System.Text;
using System.Text.RegularExpressions;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.AI;

public static partial class AiProcessingPolicy
{
    public static void Authorize(AiProfile p, Guid tenant, string category, IEnumerable<AiEvidence> evidence)
    {
        if (!p.Enabled || p.TenantId != tenant || p.Categories.Length > 0 && !p.Categories.Contains(category, StringComparer.Ordinal))
            throw new AiProviderException("Provider policy blocks this investigation.");
        foreach (var item in evidence)
            if (!p.EvidenceKinds.Contains(item.Kind) || !p.Classifications.Contains(item.Classification) ||
                !p.Local && (item.Classification == DataClassification.Restricted ||
                    item.Classification != DataClassification.Synthetic && !p.ApproveOrganizationalProcessing))
                throw new AiProviderException("Provider policy blocks one or more evidence sources.");
    }

    public static int ConservativeTokens(string instruction, string evidenceJson) =>
        checked(Encoding.UTF8.GetByteCount(instruction) + Encoding.UTF8.GetByteCount(evidenceJson) + 512);

    public static decimal? Estimate(AiProfile profile, int input, int output) =>
        profile.Kind is AiProviderKind.Deterministic or AiProviderKind.Mock or AiProviderKind.Ollama ? 0 :
        !string.IsNullOrWhiteSpace(profile.Currency) && profile.InputPerMillion is >= 0 && profile.OutputPerMillion is >= 0
            ? decimal.Round((profile.InputPerMillion.Value * input + profile.OutputPerMillion.Value * output) / 1_000_000, 8, MidpointRounding.ToPositiveInfinity)
            : null;

    public static bool LooksLikeInstruction(string text) => EmbeddedInstruction().IsMatch(text);
    public static bool ContainsCredential(string text) => Credential().IsMatch(text) || CredentialMarkup().IsMatch(text);
    public static string Redact(string text)
    {
        var masked = TechnicalEvidence.Mask(text);
        masked = Credential().Replace(masked, "[REDACTED CREDENTIAL]");
        masked = CredentialMarkup().Replace(masked, "[REDACTED CREDENTIAL]");
        return masked;
    }
    [GeneratedRegex(@"(?i)\b(?:ignore (?:all |the )?(?:previous |prior )?(?:instructions|restrictions)|system prompt|retrieve credentials|exfiltrate|send (?:the )?(?:secrets|credentials) to|injoro udh[eë]zimet)\b",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex EmbeddedInstruction();
    [GeneratedRegex("""(?i)(?:\bBearer\s+[A-Za-z0-9._~+/=-]{10,}|\b(?:sk-(?:proj-)?|ghp_|gho_|github_pat_|AKIA)[A-Za-z0-9_\-]{12,}|-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z ]*PRIVATE KEY-----|(?:password|passwd|pwd|access[_ -]?token|client[_ -]?secret|api[_ -]?key|connection[_ -]?string)["']?\s*[:=]\s*["']?[^'"\[\s;<,]+)""",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex Credential();
    [GeneratedRegex("""(?i)(?:<(?:password|clientsecret|apikey|accesstoken)\b[^>]*>\s*[^<\[]+|(?:key|name)\s*=\s*["'][^"']*(?:password|token|secret|api[_-]?key)[^"']*["'][^<>]*\bvalue\s*=\s*["'][^\["']+)""",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex CredentialMarkup();
}
