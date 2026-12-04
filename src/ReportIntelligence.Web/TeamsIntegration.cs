using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using ReportIntelligence.Application;
using ReportIntelligence.Data;
using ReportIntelligence.Teams;
using ReportIntelligence.Worker;

namespace ReportIntelligence.Web;

public sealed record TeamsConfiguration(bool Enabled, bool IncludeChannels, string? Tenant, string? ClientId,
    string? Secret, string? ApplicationId, string? ApplicationSecret)
{
    internal const string OAuth = "TeamsGraph";
    internal const string Ticket = "TeamsGraphTicket";
    public bool Delegated => Enabled && !string.IsNullOrWhiteSpace(ClientId);
    public bool Application => Enabled && !string.IsNullOrWhiteSpace(ApplicationId);
    internal IEnumerable<string> Scopes
    {
        get
        {
            yield return "https://graph.microsoft.com/Chat.Read";
            if (!IncludeChannels) yield break;
            yield return "https://graph.microsoft.com/Team.ReadBasic.All";
            yield return "https://graph.microsoft.com/Channel.ReadBasic.All";
            yield return "https://graph.microsoft.com/ChannelMessage.Read.All";
        }
    }
}

internal static class TeamsIntegration
{
    public static void AddTeams(this WebApplicationBuilder builder, WorkspaceMode mode)
    {
        var config = builder.Configuration;
        var enabled = !mode.Synthetic && config.GetValue<bool>("Teams:Enabled");
        var settings = new TeamsConfiguration(enabled, config.GetValue<bool>("Teams:IncludeDelegatedChannels"),
            config["Entra:TenantId"], config["Teams:ClientId"], config["Teams:ClientSecret"],
            config["Teams:ApplicationClientId"], config["Teams:ApplicationClientSecret"]);
        builder.Services.AddSingleton(settings);
        var approved = config.GetSection("Teams:ApplicationSources").Get<TeamsSource[]>() ?? [];
        builder.Services.AddSingleton(new TeamsRscSources(approved));
        builder.Services.AddSingleton(new TeamsGraphFeatures(settings.IncludeChannels));
        builder.Services.AddScoped<TeamsConversationAccess>();
        builder.Services.AddScoped<TeamsReads>();
        builder.Services.AddScoped<ITeamsRead>(sp => sp.GetRequiredService<TeamsReads>());
        builder.Services.AddScoped<TeamsAdministration>();
        builder.Services.AddScoped<TeamsGraphAccess>();
        builder.Services.AddScoped<TeamsSync>();
        builder.Services.AddScoped<RequestIntake>();
        builder.Services.AddSingleton<ITeamsCredentialProtector, TeamsCredentialProtector>();
        builder.Services.AddHttpClient<ITeamsTokenExchange, EntraTeamsExchange>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        if (mode.Synthetic) builder.Services.AddSingleton<ITeamsGraph, TeamsDemoProvider>();
        else builder.Services.AddHttpClient<ITeamsGraph, GraphTeamsProvider>(http => http.Timeout = TimeSpan.FromSeconds(25))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        builder.Services.AddSingleton<DeterministicRequestClassifier>();
        builder.Services.AddSingleton<MockAiRequestClassifier>();
        builder.Services.AddSingleton<IRequestClassificationService>(sp =>
            mode.Synthetic && config.GetValue<bool>("Teams:UseMockAi") ? sp.GetRequiredService<MockAiRequestClassifier>()
                : sp.GetRequiredService<DeterministicRequestClassifier>());
        builder.Services.AddSingleton(new ReportMatchingOptions(
            config.GetSection("Teams:ReportAliases").Get<Dictionary<string, string[]>>() ?? new(),
            config.GetSection("Teams:ReportConversations").Get<Dictionary<string, string[]>>() ?? new()));
        builder.Services.AddSingleton<IReportMatcher, CatalogReportMatcher>();

        if (mode.Synthetic || enabled) builder.Services.AddHostedService<TeamsSyncWorker>();
        if (!enabled) return;

        if (!Guid.TryParse(settings.Tenant, out _) || !settings.Delegated && !settings.Application
            || settings.Delegated && (!Guid.TryParse(settings.ClientId, out _) || string.IsNullOrEmpty(settings.Secret))
            || settings.Application && (!Guid.TryParse(settings.ApplicationId, out _) || string.IsNullOrEmpty(settings.ApplicationSecret)
                || approved.Length == 0 || approved.Any(x => string.IsNullOrWhiteSpace(x.ExternalId) || x.ExternalId.Length > 240
                    || !Enum.IsDefined(x.Kind) || x.Kind == TeamsKind.Channel && string.IsNullOrWhiteSpace(x.TeamId))))
            throw new InvalidOperationException("Configure the approved Teams Entra credentials and application sources.");

        var keys = config["Teams:KeyDirectory"] ?? throw new InvalidOperationException("Set Teams:KeyDirectory to the restricted key ring location.");
        var protection = builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keys))
            .SetApplicationName("ReportIntelligence");
        if (config["Teams:KeyCertificatePath"] is { Length: > 0 } path)
            protection.ProtectKeysWithCertificate(X509CertificateLoader.LoadPkcs12FromFile(path, config["Teams:KeyCertificatePassword"]));
        else if (OperatingSystem.IsWindows())
            protection.ProtectKeysWithDpapi(protectToLocalMachine: false);
        else
            throw new InvalidOperationException("A key-encryption certificate is required for Teams on this host.");

        if (!settings.Delegated) return;
        builder.Services.AddAuthentication()
            .AddCookie(TeamsConfiguration.Ticket, options =>
            {
                options.Cookie.Name = "__Host-RITeamsGrant";
                options.Cookie.Path = "/";
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.Cookie.HttpOnly = true;
                options.ExpireTimeSpan = TimeSpan.FromMinutes(3);
            })
            .AddOpenIdConnect(TeamsConfiguration.OAuth, options =>
            {
                options.Authority = $"https://login.microsoftonline.com/{settings.Tenant}/v2.0";
                options.ClientId = settings.ClientId;
                options.ClientSecret = settings.Secret;
                options.CallbackPath = "/signin-teams-graph";
                options.SignInScheme = TeamsConfiguration.Ticket;
                options.ResponseType = OpenIdConnectResponseType.Code;
                options.UsePkce = true;
                options.SaveTokens = true;
                options.MapInboundClaims = false;
                options.Scope.Clear();
                foreach (var scope in new[] { "openid", "profile", "offline_access" }.Concat(settings.Scopes)) options.Scope.Add(scope);
                options.Events.OnRemoteFailure = context =>
                {
                    context.HandleResponse();
                    context.Response.Redirect("/teams?status=AuthorizationFailed");
                    return Task.CompletedTask;
                };
                options.Events.OnTokenValidated = context =>
                {
                    var principal = context.Principal;
                    if (principal is null || !Guid.TryParse(principal.FindFirstValue("tid"), out var tenant)
                        || !Guid.TryParse(principal.FindFirstValue("oid"), out var owner)
                        || context.Properties?.Items.TryGetValue("teams_owner", out var expected) != true
                        || expected != $"{tenant:N}/{owner:N}")
                        context.Fail("The Teams sign-in must match the administration account.");
                    return Task.CompletedTask;
                };
            });
    }
}

internal sealed class TeamsCredentialProtector(IDataProtectionProvider provider) : ITeamsCredentialProtector
{
    private readonly IDataProtector protector = provider.CreateProtector("ReportIntelligence.Teams.GraphCredentials.v1");
    public string Protect(GraphCredential credential) => protector.Protect(JsonSerializer.Serialize(credential));
    public GraphCredential Unprotect(string value) => JsonSerializer.Deserialize<GraphCredential>(protector.Unprotect(value))
        ?? throw new TeamsGraphException("ReconnectRequired");
}

internal sealed class EntraTeamsExchange(HttpClient http, TeamsConfiguration settings, TimeProvider clock) : ITeamsTokenExchange
{
    public Task<GraphCredential> RefreshAsync(string refreshToken, CancellationToken token) =>
        ExchangeAsync(new()
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken,
            ["client_id"] = settings.ClientId!, ["client_secret"] = settings.Secret!,
            ["scope"] = string.Join(' ', settings.Scopes.Append("offline_access"))
        }, token);

    public Task<GraphCredential> ApplicationAsync(CancellationToken token) =>
        ExchangeAsync(new()
        {
            ["grant_type"] = "client_credentials", ["client_id"] = settings.ApplicationId!,
            ["client_secret"] = settings.ApplicationSecret!, ["scope"] = "https://graph.microsoft.com/.default"
        }, token);

    private async Task<GraphCredential> ExchangeAsync(Dictionary<string, string> form, CancellationToken token)
    {
        using var content = new FormUrlEncodedContent(form);
        using var response = await http.PostAsync($"https://login.microsoftonline.com/{settings.Tenant}/oauth2/v2.0/token", content, token);
        if (!response.IsSuccessStatusCode)
            throw new TeamsGraphException((int)response.StatusCode is 400 or 401 ? "ReconnectRequired" : "EntraUnavailable");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
        var root = json.RootElement;
        var access = root.GetProperty("access_token").GetString() ?? throw new TeamsGraphException("ReconnectRequired");
        var refresh = root.TryGetProperty("refresh_token", out var r) ? r.GetString() : null;
        if (!root.TryGetProperty("expires_in", out var e) || !int.TryParse(e.ToString(), NumberStyles.None,
            CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > 86400) throw new TeamsGraphException("InvalidTokenLifetime");
        return new(access, refresh, clock.GetUtcNow().AddSeconds(seconds));
    }
}