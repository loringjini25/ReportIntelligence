using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ReportIntelligence.SecurityTests;

public sealed class AccessTests
{
    private static readonly string Token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    [Theory]
    [InlineData("/mcp")]
    [InlineData("/api/v1/status")]
    [InlineData("/openapi/v1.json")]
    public async Task MachineEndpointsRejectMissingAndInvalidCredentials(string path)
    {
        using var host = Host();
        using var client = host.CreateClient();
        using var anonymous = await ReadAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new string('a', 64));
        using var invalid = await ReadAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);

        Task<HttpResponseMessage> ReadAsync() => path == "/mcp"
            ? client.PostAsync(path, Json("{}")) : client.GetAsync(path);
    }

    [Fact]
    public async Task McpCannotBeInitializedWhenNoDemoCredentialIsConfigured()
    {
        using var host = Host("");
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var response = await client.PostAsync("/mcp", Json("{}"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ReviewRequiresAntiforgeryAndNoWriteRoutesExistInTheReadApi()
    {
        using var host = Host();
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var blockedReview = await client.PostAsync("/requests/RI-101/review",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["decision"] = "Approve", ["version"] = "0" }));
        Assert.Equal(HttpStatusCode.BadRequest, blockedReview.StatusCode);
        using var blockedApi = await client.PostAsync("/api/v1/requests/RI-101", Json("{}"));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, blockedApi.StatusCode);
    }

    [Fact]
    public async Task DemoRejectsAnUnrecognizedHost()
    {
        using var host = Host();
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Host = "untrusted.invalid";
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task MachineRateLimitReturnsTooManyRequestsAfterSixtyRequests()
    {
        using var host = Host();
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        for (var index = 0; index < 60; index++)
        {
            using var response = await client.GetAsync("/api/v1/status");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using var limited = await client.GetAsync("/api/v1/status");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    private static StringContent Json(string value) => new(value, System.Text.Encoding.UTF8, "application/json");

    private static TestHost Host(string? token = null) => new(token ?? Token);

    private sealed class TestHost(string token) : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    [HostDefaults.EnvironmentKey] = "Testing",
                    ["Workspace:Synthetic"] = "true",
                    ["Workspace:DemoToken"] = token
                }));
            return base.CreateHost(builder);
        }
    }
}