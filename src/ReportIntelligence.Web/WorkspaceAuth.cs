using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using ModelContextProtocol.AspNetCore.Authentication;
using ReportIntelligence.Application;

namespace ReportIntelligence.Web;

public static class WorkspaceAuth
{
    public const string BrowserRead = "browser-read";
    public const string BrowserReview = "browser-review";
    public const string TeamsAdmin = "teams-admin";
    public const string ReportsAdmin = "reports-admin";
    public const string MachineRead = "machine-read";
    public const string McpRead = "mcp-read";
    internal const string McpBearer = "McpBearer";
    private const string Demo = "demo";
    private const string Reader = "Reports.Read";
    private const string Reviewer = "Reports.Review";
    private const string ReadScope = "mcp.read";

    public static void AddWorkspaceAuthentication(
        this IServiceCollection services, IConfiguration configuration, WorkspaceMode mode)
    {
        var auth = services.AddAuthentication();
        var machineScheme = mode.Synthetic ? Demo : JwtBearerDefaults.AuthenticationScheme;
        var mcpScheme = machineScheme;
        var remoteMcp = false;

        if (mode.Synthetic)
        {
            var token = configuration["Workspace:DemoToken"];
            if (token is { Length: > 0 and < 43 or > 512 })
            {
                throw new InvalidOperationException("Use a randomly generated demo token from 43 to 512 characters.");
            }

            services.AddSingleton(new DemoCredential(string.IsNullOrEmpty(token) ? null : Hash(token)));
            auth.AddScheme<AuthenticationSchemeOptions, DemoTokenHandler>(Demo, _ => { });
        }
        else
        {
            var tenant = Id(configuration, "TenantId");
            var browserClient = Id(configuration, "BrowserClientId");
            var apiAudience = Id(configuration, "ApiAudience");
            var secret = configuration["Entra:BrowserClientSecret"];
            if (string.IsNullOrWhiteSpace(secret) || browserClient == apiAudience)
            {
                throw new InvalidOperationException("Configure a secret and distinct Entra browser and API registrations.");
            }

            var authority = $"https://login.microsoftonline.com/{tenant}/v2.0";
            auth.AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, options =>
            {
                options.ForwardChallenge = OpenIdConnectDefaults.AuthenticationScheme;
                options.Cookie.Name = "__Host-ReportIntelligence";
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.Cookie.Path = "/";
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.ExpireTimeSpan = TimeSpan.FromHours(1);
            });
            auth.AddOpenIdConnect(OpenIdConnectDefaults.AuthenticationScheme, options =>
            {
                options.Authority = authority;
                options.ClientId = browserClient;
                options.ClientSecret = secret;
                options.ResponseType = OpenIdConnectResponseType.Code;
                options.UsePkce = true;
                options.MapInboundClaims = false;
                options.TokenValidationParameters.RoleClaimType = "roles";
            });
            auth.AddJwtBearer(options => ConfigureBearer(options, authority, apiAudience));

            if (!string.IsNullOrWhiteSpace(configuration["Mcp:ResourceUrl"]))
            {
                var resource = ResourceUri(configuration);
                remoteMcp = true;
                mcpScheme = McpBearer;
                auth.AddJwtBearer(McpBearer, options =>
                {
                    ConfigureBearer(options, authority, apiAudience);
                    options.ForwardChallenge = McpAuthenticationDefaults.AuthenticationScheme;
                });
                auth.AddMcp(options =>
                {
                    options.ResourceMetadataUri = new Uri(resource, "/.well-known/oauth-protected-resource/mcp");
                    options.ResourceMetadata = new()
                    {
                        Resource = resource.AbsoluteUri,
                        ResourceName = "ReportIntelligence",
                        AuthorizationServers = [authority],
                        BearerMethodsSupported = ["header"],
                        ScopesSupported = [$"api://{apiAudience}/{ReadScope}"]
                    };
                });
            }
        }

        services.AddAuthorization(options =>
        {
            options.AddPolicy(ReportsAdmin, policy =>
            {
                if (mode.Synthetic) policy.RequireAssertion(_ => true);
                else policy.AddAuthenticationSchemes(CookieAuthenticationDefaults.AuthenticationScheme)
                    .RequireAuthenticatedUser().RequireRole("Reports.Admin");
            });
            options.AddPolicy(BrowserRead, policy =>
            {
                if (mode.Synthetic) policy.RequireAssertion(_ => true);
                else policy.AddAuthenticationSchemes(CookieAuthenticationDefaults.AuthenticationScheme)
                    .RequireAuthenticatedUser().RequireRole(Reader, Reviewer);
            });
            options.AddPolicy(BrowserReview, policy =>
            {
                if (mode.Synthetic) policy.RequireAssertion(_ => true);
                else policy.AddAuthenticationSchemes(CookieAuthenticationDefaults.AuthenticationScheme)
                    .RequireAuthenticatedUser().RequireRole(Reviewer);
            });
            options.AddPolicy(TeamsAdmin, policy =>
            {
                if (mode.Synthetic) policy.RequireAssertion(_ => true);
                else policy.AddAuthenticationSchemes(CookieAuthenticationDefaults.AuthenticationScheme)
                    .RequireAuthenticatedUser().RequireRole("Teams.Admin");
            });
            options.AddPolicy(MachineRead, policy =>
                policy.AddAuthenticationSchemes(machineScheme).RequireAuthenticatedUser().RequireRole(Reader, Reviewer));
            options.AddPolicy(McpRead, policy =>
            {
                policy.AddAuthenticationSchemes(mcpScheme).RequireAuthenticatedUser().RequireRole(Reader, Reviewer);
                if (remoteMcp)
                {
                    policy.RequireAssertion(context => context.User.FindAll("scp").SelectMany(
                        x => x.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Contains(ReadScope, StringComparer.Ordinal));
                }
            });
        });
    }

    private static void ConfigureBearer(JwtBearerOptions options, string authority, string audience)
    {
        options.Authority = authority;
        options.Audience = audience;
        options.MapInboundClaims = false;
        options.IncludeErrorDetails = false;
        options.TokenValidationParameters.ValidateIssuerSigningKey = true;
        options.TokenValidationParameters.RoleClaimType = "roles";
    }

    private static Uri ResourceUri(IConfiguration configuration)
    {
        if (!Uri.TryCreate(configuration["Mcp:ResourceUrl"], UriKind.Absolute, out var value)
            || value.Scheme != Uri.UriSchemeHttps || value.AbsolutePath != "/mcp"
            || value.UserInfo.Length + value.Query.Length + value.Fragment.Length != 0)
        {
            throw new InvalidOperationException("Configure Mcp:ResourceUrl as the exact HTTPS MCP endpoint ending in /mcp.");
        }

        return value;
    }

    private static string Id(IConfiguration configuration, string name) =>
        Guid.TryParse(configuration[$"Entra:{name}"], out var value) && value != Guid.Empty
            ? value.ToString() : throw new InvalidOperationException($"Configure Entra:{name} with a non-empty GUID.");

    internal static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}

internal sealed record DemoCredential(byte[]? Digest);

internal sealed class DemoTokenHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, DemoCredential credential)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (credential.Digest is null
            || !AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var header)
            || !string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            || header.Parameter is not { Length: >= 43 and <= 512 } token
            || !CryptographicOperations.FixedTimeEquals(WorkspaceAuth.Hash(token), credential.Digest))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity(
            [new(ClaimTypes.NameIdentifier, "demo-mcp-reader"), new(ClaimTypes.Role, "Reports.Read")], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new(new ClaimsPrincipal(identity), Scheme.Name)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        return base.HandleChallengeAsync(properties);
    }
}
