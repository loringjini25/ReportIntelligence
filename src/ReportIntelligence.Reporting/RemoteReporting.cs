using System.Net;
using System.Text.Json;
using ReportIntelligence.Core;

namespace ReportIntelligence.Reporting;

public sealed record ReportingEnvironment(string Id, SourceKind Kind, string Endpoint, string[] ApprovedContainers,
    bool Approved = false, bool WindowsAuthentication = false, string? TokenEnvironmentVariable = null);
public sealed record RemoteReport(string Id, string Name, ReportFormat Format, string? Model, string? Modified);
public interface IRemoteReportingProvider
{
    string EnvironmentId { get; }
    SourceKind Kind { get; }
    IReadOnlyList<ProviderCapability> Capabilities { get; }
    Task<IReadOnlyList<RemoteReport>> DiscoverAsync(string container, CancellationToken token);
    Task<InspectionResult> InspectAsync(string container, string reportId, ReportFormat format, CancellationToken token);
}

// Operator-configured origins only. Redirects, proxies, caller URLs and mutation verbs are excluded.
public sealed class ReportingHttp(HttpClient http, ReportingEnvironment environment)
{
    public async Task<byte[]> GetAsync(string route, CancellationToken token, bool optional = false)
    {
        if (!environment.Approved || !Uri.TryCreate(environment.Endpoint.TrimEnd('/') + "/", UriKind.Absolute, out var origin)
            || origin.Scheme != "https" || !string.IsNullOrEmpty(origin.UserInfo) || !string.IsNullOrEmpty(origin.Query)
            || !string.IsNullOrEmpty(origin.Fragment) || route.Contains("..", StringComparison.Ordinal)
            || Uri.TryCreate(route, UriKind.Absolute, out _)) throw new UnauthorizedAccessException("Reporting origin is not approved.");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(origin, route));
        if (request.RequestUri!.Authority != origin.Authority || !request.RequestUri.AbsolutePath.StartsWith(origin.AbsolutePath, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Reporting route leaves the approved API.");
        if (environment.TokenEnvironmentVariable is { } variable)
        {
            var secret = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrWhiteSpace(secret)) throw new UnauthorizedAccessException("Reporting credential is unavailable.");
            request.Headers.Authorization = new("Bearer", secret);
        }
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (optional && response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound) return [];
        if (!response.IsSuccessStatusCode) throw new InvalidDataException("Reporting API did not return successful read evidence.");
        if (response.Content.Headers.ContentLength > ReportFiles.MaximumDefinitionBytes) throw new InvalidDataException("Reporting response exceeds size limit.");
        using var stream = await response.Content.ReadAsStreamAsync(token);
        var bytes = new byte[ReportFiles.MaximumDefinitionBytes + 1];
        var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, token);
        if (count > ReportFiles.MaximumDefinitionBytes) throw new InvalidDataException("Reporting response exceeds size limit.");
        return bytes[..count];
    }
    public async Task<JsonDocument> JsonAsync(string route, CancellationToken token) =>
        JsonDocument.Parse(await GetAsync(route, token), new JsonDocumentOptions { MaxDepth = 64 });
}
