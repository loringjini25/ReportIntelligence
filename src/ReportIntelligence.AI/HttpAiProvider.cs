using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ReportIntelligence.Core;

namespace ReportIntelligence.AI;

public sealed class HttpAiProvider : IAiProvider
{
    private static readonly HttpClient DefaultHttp = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient http;
    public HttpAiProvider() : this(DefaultHttp) { }
    public HttpAiProvider(HttpClient http) => this.http = http;
    public bool Supports(AiProviderKind kind) => kind is not (AiProviderKind.Mock or AiProviderKind.Deterministic);

    public AiProviderStatus Describe(AiProfile p, bool enabled) => new(p.Id, p.Name, p.Kind, p.Model, enabled, p.Local,
        Native(p) ? "JSON schema plus application validation" : "JSON prompt plus application validation",
        p.Kind != AiProviderKind.AzureOpenAI, true, false, false, false, true, p.InputLimit, p.OutputLimit, p.Currency);

    private static bool Native(AiProfile profile) => profile.NativeSchema && profile.Kind is
        AiProviderKind.OpenAI or AiProviderKind.AzureOpenAI or AiProviderKind.Ollama or AiProviderKind.OpenAICompatible;

    public async Task<bool?> ProbeAsync(AiProfile profile, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(profile.Seconds, 1, 60)));
        var route = profile.Kind switch
        {
            AiProviderKind.Ollama => "api/tags",
            AiProviderKind.AzureOpenAI => "openai/v1/models",
            AiProviderKind.Anthropic => "v1/models/" + Uri.EscapeDataString(profile.Model),
            _ => "v1/models/" + Uri.EscapeDataString(profile.Model)
        };
        using var response = await Send(profile, HttpMethod.Get, route, null, timeout.Token);
        if (profile.Kind == AiProviderKind.AzureOpenAI) return null;
        if (profile.Kind == AiProviderKind.Ollama)
            return response.RootElement.GetProperty("models").EnumerateArray()
                .Any(x => Read(x, "name") == profile.Model || Read(x, "model") == profile.Model || Read(x, "name") == profile.Model + ":latest");
        return Read(response.RootElement, "id") == profile.Model;
    }

    public async Task<AiProviderResponse> ExecuteAsync(AiProfile p, AiInvocation request, CancellationToken token)
    {
        var messages = new[] { new { role = "system", content = request.TrustedInstruction }, new { role = "user", content = request.EvidenceJson } };
        var body = new Dictionary<string, object> { ["model"] = p.Model };
        string route;
        switch (p.Kind)
        {
            case AiProviderKind.Anthropic:
                route = "v1/messages";
                body["system"] = request.TrustedInstruction;
                body["messages"] = messages[1..];
                body["max_tokens"] = request.OutputLimit;
                break;
            case AiProviderKind.Ollama:
                route = "api/chat";
                body["messages"] = messages;
                body["stream"] = false;
                body["format"] = Native(p) ? RecommendationContract.Schema : "json";
                body["options"] = new { num_predict = request.OutputLimit };
                break;
            default:
                route = p.Kind == AiProviderKind.AzureOpenAI ? "openai/v1/chat/completions" : "v1/chat/completions";
                body["messages"] = messages;
                body["stream"] = false;
                body[p.Kind == AiProviderKind.OpenAICompatible ? "max_tokens" : "max_completion_tokens"] = request.OutputLimit;
                if (Native(p)) body["response_format"] = new
                {
                    type = "json_schema", json_schema = new { name = "report_investigation", strict = true, schema = RecommendationContract.Schema }
                };
                break;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(p.Seconds, 1, 60)));
        using var response = await Send(p, HttpMethod.Post, route, body, timeout.Token);
        try { return Parse(p, response.RootElement); }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            throw new AiProviderException("Provider response did not match its protocol.");
        }
    }

    private static AiProviderResponse Parse(AiProfile p, JsonElement root)
    {
        if (p.Kind == AiProviderKind.Anthropic)
        {
            var content = root.GetProperty("content").EnumerateArray().ToArray();
            if (content.Length != 1 || Read(content[0], "type") != "text" || Read(root, "stop_reason") is "tool_use" or "max_tokens")
                throw new AiProviderException("Provider response was incomplete or requested a tool.");
            return new(Read(content[0], "text"), Count(root, "usage", "input_tokens"), Count(root, "usage", "output_tokens"));
        }
        if (p.Kind == AiProviderKind.Ollama)
        {
            var message = root.GetProperty("message");
            RejectTools(message);
            if (Read(root, "done_reason") == "length") throw new AiProviderException("Provider response was incomplete.");
            return new(Read(message, "content"), Number(root, "prompt_eval_count"), Number(root, "eval_count"));
        }
        var choice = root.GetProperty("choices")[0];
        var reply = choice.GetProperty("message");
        RejectTools(reply);
        if (Read(choice, "finish_reason") != "stop" || Read(reply, "refusal").Length > 0)
            throw new AiProviderException("Provider response was incomplete or refused.");
        return new(Read(reply, "content"), Count(root, "usage", "prompt_tokens"), Count(root, "usage", "completion_tokens"));
    }

    private static void RejectTools(JsonElement message)
    {
        foreach (var key in new[] { "tool_calls", "function_call" })
            if (message.TryGetProperty(key, out var calls) && calls.ValueKind != JsonValueKind.Null &&
                !(calls.ValueKind == JsonValueKind.Array && calls.GetArrayLength() == 0))
                throw new AiProviderException("Provider requested an unauthorized tool.");
    }

    private async Task<JsonDocument> Send(AiProfile p, HttpMethod method, string route, object? body, CancellationToken token)
    {
        var origin = ApprovedOrigin(p);
        using var request = new HttpRequestMessage(method, new Uri(origin, route));
        if (body is not null) request.Content = JsonContent.Create(body);
        if (p.Kind != AiProviderKind.Ollama)
        {
            var secret = p.SecretVariable is { Length: > 0 } key ? Environment.GetEnvironmentVariable(key) : null;
            if (string.IsNullOrWhiteSpace(secret) || secret.Any(x => char.IsWhiteSpace(x) || char.IsControl(x)))
                throw new AiProviderException("Provider credential unavailable.");
            if (p.Kind == AiProviderKind.Anthropic)
            {
                request.Headers.Add("x-api-key", secret);
                request.Headers.Add("anthropic-version", "2023-06-01");
            }
            else if (p.Kind == AiProviderKind.AzureOpenAI && p.Authentication == "ApiKey") request.Headers.Add("api-key", secret);
            else request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        }
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode)
            throw new AiProviderException("Provider returned HTTP " + (int)response.StatusCode,
                response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || (int)response.StatusCode >= 500);
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var data = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(buffer, token)) != 0)
        {
            if (data.Length + read > 128 * 1024) throw new AiProviderException("Provider response exceeded the size limit.");
            data.Write(buffer, 0, read);
        }
        return JsonDocument.Parse(data.ToArray(), new() { MaxDepth = 24 });
    }

    public static Uri ApprovedOrigin(AiProfile profile)
    {
        if (!profile.Enabled || string.IsNullOrWhiteSpace(profile.Model) || profile.Model.Length > 150 ||
            !Uri.TryCreate(profile.Origin, UriKind.Absolute, out var origin) || origin.UserInfo.Length != 0 ||
            origin.Fragment.Length != 0 || origin.Query.Length != 0 || origin.AbsolutePath != "/")
            throw new AiProviderException("Provider endpoint is not approved.");
        var safe = profile.Kind switch
        {
            AiProviderKind.Ollama => origin.Scheme == "http" && origin.Host is "127.0.0.1" or "[::1]" && origin.Port == 11434,
            AiProviderKind.OpenAI => origin.Scheme == "https" && origin.Host == "api.openai.com" && origin.IsDefaultPort,
            AiProviderKind.Anthropic => origin.Scheme == "https" && origin.Host == "api.anthropic.com" && origin.IsDefaultPort,
            AiProviderKind.AzureOpenAI => origin.Scheme == "https" && origin.IsDefaultPort
                && (origin.Host.EndsWith(".openai.azure.com", StringComparison.Ordinal) || origin.Host.EndsWith(".services.ai.azure.com", StringComparison.Ordinal)),
            AiProviderKind.OpenAICompatible => origin.Scheme == "https" && origin.IsDefaultPort && origin.HostNameType == UriHostNameType.Dns
                && !origin.IsLoopback && origin.Host.Contains('.') && !origin.Host.EndsWith(".local", StringComparison.Ordinal),
            _ => false
        };
        return safe ? origin : throw new AiProviderException("Provider origin violates policy.");
    }

    private static string Read(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private static int? Count(JsonElement node, string container, string name) =>
        node.TryGetProperty(container, out var value) ? Number(value, name) : null;
    private static int? Number(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= 0
            ? number : null;
}
