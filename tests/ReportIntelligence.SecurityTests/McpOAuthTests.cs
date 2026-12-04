using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using Xunit;

namespace ReportIntelligence.SecurityTests;

public sealed class McpOAuthTests
{
    private const string Tenant = "80e408f4-2da8-4a8a-a47a-84ee9337714f";
    private const string Audience = "fe08b986-5868-46bb-b470-efa5f559b1f1";
    private const string Authority = $"https://login.microsoftonline.com/{Tenant}/v2.0";
    private const string ResourceUrl = "https://reports.example.invalid/mcp";
    private const string Metadata = "/.well-known/oauth-protected-resource/mcp";
    private static readonly SymmetricSecurityKey SigningKey = new(RandomNumberGenerator.GetBytes(32));

    [Fact]
    public async Task UnauthorizedClientReceivesOAuthChallengeAndResourceMetadata()
    {
        using var host = new OAuthHost();
        using var client = CreateClient(host);

        using var response = await client.PostAsJsonAsync("/mcp", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var challenge = Assert.Single(response.Headers.WwwAuthenticate);
        Assert.Equal("Bearer", challenge.Scheme);
        Assert.Contains("https://reports.example.invalid" + Metadata, challenge.Parameter);
        var metadata = await client.GetFromJsonAsync<JsonElement>(Metadata);
        Assert.Equal(ResourceUrl, metadata.GetProperty("resource").GetString());
        Assert.Equal(Authority, metadata.GetProperty("authorization_servers")[0].GetString());
        Assert.Equal($"api://{Audience}/mcp.read", metadata.GetProperty("scopes_supported")[0].GetString());
    }

    [Theory]
    [InlineData("Reports.Read", "unrelated", Audience, HttpStatusCode.Forbidden)]
    [InlineData("Unrelated", "mcp.read", Audience, HttpStatusCode.Forbidden)]
    [InlineData("Reports.Read", "mcp.read", "incorrect-audience", HttpStatusCode.Unauthorized)]
    public async Task McpRequiresTheApiAudienceReadRoleAndDelegatedScope(
        string role, string scope, string audience, HttpStatusCode expected)
    {
        using var host = new OAuthHost();
        using var client = CreateClient(host);
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(role, scope, audience));
        using var response = await client.PostAsJsonAsync("/mcp", new { });
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task ScopedReaderCanDiscoverTools()
    {
        using var host = new OAuthHost();
        using var http = CreateClient(host);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            Token("Reports.Read", "profile mcp.read", Audience));
        var transport = new HttpClientTransport(new()
        {
            Endpoint = new Uri(ResourceUrl),
            TransportMode = HttpTransportMode.StreamableHttp
        }, http);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.Contains(tools, x => x.Name == "get_system_status");
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> host) =>
        host.CreateClient(new() { BaseAddress = new("https://reports.example.invalid"), AllowAutoRedirect = false });

    private static string Token(string role, string scope, string audience)
    {
        var now = DateTime.UtcNow;
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            Authority, audience, [new Claim("roles", role), new Claim("scp", scope), new Claim("oid", Tenant)],
            now.AddMinutes(-1), now.AddMinutes(5), new SigningCredentials(SigningKey, SecurityAlgorithms.HmacSha256)));
    }

    private sealed class OAuthHost : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    [HostDefaults.EnvironmentKey] = "Testing",
                    ["Workspace:Synthetic"] = "false",
                    ["AllowedHosts"] = "reports.example.invalid",
                    ["Entra:TenantId"] = Tenant,
                    ["Entra:BrowserClientId"] = "b5cf1691-0648-4c01-aa10-7adeb7ddfbde",
                    ["Entra:BrowserClientSecret"] = Guid.NewGuid().ToString(),
                    ["Entra:ApiAudience"] = Audience,
                    ["Mcp:ResourceUrl"] = ResourceUrl
                }));
            return base.CreateHost(builder);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.ConfigureServices(services =>
            services.PostConfigure<JwtBearerOptions>("McpBearer", options =>
            {
                options.Configuration = new OpenIdConnectConfiguration { Issuer = Authority };
                options.Configuration.SigningKeys.Add(SigningKey);
                options.ConfigurationManager = new Microsoft.IdentityModel.Protocols.StaticConfigurationManager<OpenIdConnectConfiguration>(
                    options.Configuration);
            }));
    }
}