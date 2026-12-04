using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using ReportIntelligence.Application;
using ReportIntelligence.Core;
using ReportIntelligence.Data;
using ReportIntelligence.Infrastructure;
using Xunit;

namespace ReportIntelligence.SecurityTests;

public sealed class McpOAuthTests
{
    private const string Tenant = "80e408f4-2da8-4a8a-a47a-84ee9337714f";
    private const string Audience = "fe08b986-5868-46bb-b470-efa5f559b1f1";
    private const string Authority = $"https://login.microsoftonline.com/{Tenant}/v2.0";
    private const string ResourceUrl = "https://reports.example.invalid/mcp";
    private const string Metadata = "/.well-known/oauth-protected-resource/mcp";
    private static readonly Guid OtherObject = Guid.NewGuid();
    private static readonly Guid OtherTenant = Guid.NewGuid();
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

    [Fact]
    public async Task ResourceGrantsFilterBeforePaginationAndProtectCatalogAndInvestigations()
    {
        using var host = new OAuthHost(withResources: true);
        using var http = CreateClient(host);
        await SeedResourcesAsync(host);
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token("Reports.Read", "mcp.read", Audience));
        await using var client = await ConnectAsync(http);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        var page = await client.CallToolAsync("get_report_catalog",
            new Dictionary<string, object?> { ["limit"] = 1 }, cancellationToken: timeout.Token);
        Assert.Equal("department-totals", page.StructuredContent?.GetProperty("items")[0].GetProperty("id").GetString());
        Assert.Equal(1, page.StructuredContent?.GetProperty("nextOffset").GetInt32());

        var next = await client.CallToolAsync("get_report_catalog",
            new Dictionary<string, object?> { ["offset"] = 1, ["limit"] = 1 }, cancellationToken: timeout.Token);
        Assert.Equal("weekly-revenue", next.StructuredContent?.GetProperty("items")[0].GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, next.StructuredContent?.GetProperty("nextOffset").ValueKind);

        var requests = await client.CallToolAsync("get_change_requests",
            new Dictionary<string, object?> { ["limit"] = 1 }, cancellationToken: timeout.Token);
        Assert.Equal("RI-103", requests.StructuredContent?.GetProperty("items")[0].GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, requests.StructuredContent?.GetProperty("nextOffset").ValueKind);
        var visible = await client.CallToolAsync("get_investigation_results", Args("RI-103"), cancellationToken: timeout.Token);
        Assert.Contains("DepartmentGroup", visible.StructuredContent?.GetProperty("proposed").GetString());

        foreach (var id in new[] { "RI-101", "RI-102", "missing" })
        {
            var denied = await client.CallToolAsync("get_investigation_results", Args(id), cancellationToken: timeout.Token);
            Assert.True(denied.IsError);
            Assert.Null(denied.StructuredContent);
            using var blockedApi = await http.GetAsync("/api/v1/requests/" + id, timeout.Token);
            Assert.Equal(HttpStatusCode.NotFound, blockedApi.StatusCode);
        }

        var blockedReport = await client.CallToolAsync("get_report_definition", Args("reservations"), cancellationToken: timeout.Token);
        Assert.True(blockedReport.IsError);
        using var blockedReportApi = await http.GetAsync("/api/v1/reports/reservations", timeout.Token);
        Assert.Equal(HttpStatusCode.NotFound, blockedReportApi.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResourceGrantsDoNotCarryOverToOtherPrincipals(bool includeIdentity)
    {
        using var host = new OAuthHost(withResources: true);
        using var http = CreateClient(host);
        await SeedResourcesAsync(host);
        http.DefaultRequestHeaders.Authorization = new("Bearer",
            Token("Reports.Read", "mcp.read", Audience, includeIdentity ? OtherObject.ToString() : ""));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var client = await ConnectAsync(http);
        var catalog = await client.CallToolAsync("get_report_catalog", cancellationToken: timeout.Token);
        var requests = await client.CallToolAsync("get_change_requests", cancellationToken: timeout.Token);
        Assert.Empty(catalog.StructuredContent!.Value.GetProperty("items").EnumerateArray());
        Assert.Empty(requests.StructuredContent!.Value.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task ScopedReviewRequiresBothGrantsAndWritesOnlyTheVisibleInvestigation()
    {
        using var host = new OAuthHost(withResources: true);
        await SeedResourcesAsync(host);
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var http = services.GetRequiredService<IHttpContextAccessor>();
        http.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("tid", Tenant), new Claim("oid", Tenant), new Claim("roles", "Reports.Review")],
                "fixture", "oid", "roles"))
        };
        try
        {
            var workflow = services.GetRequiredService<IReviewWorkflow>();
            Assert.Equal(ReviewOutcome.Missing, await workflow.RecordAsync(
                "RI-101", 0, ReviewDecision.Approve, Tenant, CancellationToken.None));
            Assert.Equal(ReviewOutcome.Missing, await workflow.RecordAsync(
                "RI-102", 0, ReviewDecision.Approve, Tenant, CancellationToken.None));
            Assert.Equal(ReviewOutcome.Recorded, await workflow.RecordAsync(
                "RI-103", 0, ReviewDecision.Approve, Tenant, CancellationToken.None));
            var investigation = await services.GetRequiredService<IInvestigationReader>()
                .FindAsync("RI-103", CancellationToken.None);
            Assert.Equal(ReviewStatus.Approved, investigation?.Request.Status);
            Assert.Equal(Tenant, Assert.Single(investigation!.History).Actor);
        }
        finally
        {
            http.HttpContext = null;
        }
    }

    private static Dictionary<string, object?> Args(string id) => new() { ["id"] = id };

    private static async Task SeedResourcesAsync(OAuthHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkspaceDb>();
        await DemoSeed.InitializeAsync(db, CancellationToken.None);
        db.ResourceGrants.AddRange(
            Grant(Tenant, Tenant, WorkspaceResourceKind.Report, "department-totals"),
            Grant(Tenant, Tenant, WorkspaceResourceKind.Report, "weekly-revenue"),
            Grant(Tenant, Tenant, WorkspaceResourceKind.Investigation, "RI-103"),
            Grant(Tenant, Tenant, WorkspaceResourceKind.Investigation, "RI-102"),
            Grant(OtherTenant.ToString(), Tenant, WorkspaceResourceKind.Report, "reservations"),
            Grant(OtherTenant.ToString(), OtherObject.ToString(), WorkspaceResourceKind.Report, "department-totals"));
        await db.SaveChangesAsync();
    }

    private static WorkspaceResourceGrant Grant(string tenant, string actor, WorkspaceResourceKind kind, string id) =>
        new() { TenantId = Guid.Parse(tenant), ObjectId = Guid.Parse(actor), Kind = kind, ResourceId = id };

    private static async Task<McpClient> ConnectAsync(HttpClient http)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return await McpClient.CreateAsync(new HttpClientTransport(new()
        {
            Endpoint = new Uri(ResourceUrl),
            TransportMode = HttpTransportMode.StreamableHttp
        }, http), cancellationToken: timeout.Token);
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> host) =>
        host.CreateClient(new() { BaseAddress = new("https://reports.example.invalid"), AllowAutoRedirect = false });

    private static string Token(string role, string scope, string audience, string actor = Tenant)
    {
        var now = DateTime.UtcNow;
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            Authority, audience, [new Claim("roles", role), new Claim("scp", scope), new Claim("tid", Tenant), new Claim("oid", actor)],
            now.AddMinutes(-1), now.AddMinutes(5), new SigningCredentials(SigningKey, SecurityAlgorithms.HmacSha256)));
    }

    private sealed class OAuthHost(bool withResources = false) : WebApplicationFactory<Program>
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
        {
            foreach (var scheme in new[] { "McpBearer", JwtBearerDefaults.AuthenticationScheme })
            {
                services.PostConfigure<JwtBearerOptions>(scheme, options =>
                {
                    options.Configuration = new OpenIdConnectConfiguration { Issuer = Authority };
                    options.Configuration.SigningKeys.Add(SigningKey);
                    options.ConfigurationManager = new Microsoft.IdentityModel.Protocols.StaticConfigurationManager<OpenIdConnectConfiguration>(
                        options.Configuration);
                });
            }

            if (!withResources) return;
            services.RemoveAll<IDbContextOptionsConfiguration<WorkspaceDb>>();
            services.RemoveAll<DbContextOptions<WorkspaceDb>>();
            var database = Guid.NewGuid().ToString();
            services.AddDbContext<WorkspaceDb>(options => options.UseInMemoryDatabase(database));
            services.RemoveAll<IReportCatalog>();
            services.AddSingleton<IReportCatalog>(new ReportCatalog(
            [
                new(new("department-totals", "Department totals", ReportFormat.RDL, "Fixture"), [], []),
                new(new("reservations", "Reservation channels", ReportFormat.PBIP, "Fixture"), [], []),
                new(new("weekly-revenue", "Weekly revenue", ReportFormat.PBIX, "Fixture"), [], [])
            ]));
        });
    }
}