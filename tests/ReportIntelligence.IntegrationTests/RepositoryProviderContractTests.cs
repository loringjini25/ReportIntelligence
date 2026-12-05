using System.Net;
using System.Text;
using System.Text.Json;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;
using ReportIntelligence.Repositories;
using Xunit;

namespace ReportIntelligence.IntegrationTests;

public sealed class RepositoryProviderContractTests
{
    [Fact]
    public async Task VisualSvnUsesConstrainedReadCommandsAndKeepsApprovedPath()
    {
        var trace = new List<string[]>();
        var p = new TechnicalProfile { Kind = TechnicalKind.VisualSvn, Endpoint = "https://svn.example.test/reporting",
            ClientConfigDirectory = Path.GetTempPath(), Scopes = ["approved"], Revision = "HEAD" };
        var provider = new MockSvn(trace);
        var file = Assert.Single(await provider.DiscoverAsync(p, default));
        var evidence = await provider.InspectAsync(p, file, "3", default);
        Assert.Equal("SELECT 3;", evidence.Definition);
        Assert.Contains(evidence.Properties, x => x.Name == "3" && x.Category == "Revision");
        Assert.All(trace, args =>
        {
            Assert.Equal("--non-interactive", args[0]);
            Assert.Contains("--no-auth-cache", args);
            Assert.Contains(args[4], new[] { "info", "list", "cat", "log" });
            Assert.StartsWith("https://svn.example.test/reporting", args[^1], StringComparison.Ordinal);
        });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => provider.InspectAsync(p, file, "99", default));
    }

    [Fact]
    public async Task GitHubUsesOnlyGetAndChecksCommittedModeBeforeReturningContents()
    {
        const string sha = "1234567890123456789012345678901234567890";
        using var handler = new GitHubFixture(sha);
        using var http = new HttpClient(handler);
        var provider = new MockGitHub(http);
        var p = new TechnicalProfile { Kind = TechnicalKind.GitHub, Endpoint = "fixture/reports", Scopes = ["approved"], Revision = "develop" };
        var file = Assert.Single(await provider.DiscoverAsync(p, default));
        var definition = await provider.InspectAsync(p, file, null, default);
        Assert.Equal(sha, definition.Revision);
        Assert.Equal("SELECT 1;", definition.Definition);
        Assert.All(handler.Routes, path => Assert.StartsWith("/repos/fixture/reports/", path, StringComparison.Ordinal));
        handler.Link = true;
        await Assert.ThrowsAsync<InvalidDataException>(() => provider.InspectAsync(p, file, null, default));
    }

    [Fact]
    public void MasksCommonConfigurationSecretFieldsBeforeCapture()
    {
        var input = """
            {"password": "test-credential", "token": "fixture-token"}
            <password>fake-secret-text</password><add key="ApiSecret" value="fake-secret-attribute" />
            """;
        var masked = TechnicalEvidence.Mask(input);
        Assert.DoesNotContain("test-credential", masked);
        Assert.DoesNotContain("fixture-token", masked);
        Assert.DoesNotContain("fake-secret-text", masked);
        Assert.DoesNotContain("fake-secret-attribute", masked);
    }

    private sealed class MockSvn(List<string[]> trace) : RepositoryInvestigationProvider
    {
        protected override Task<string> RunSvn(TechnicalProfile profile, string[] arguments, CancellationToken token, int max)
        {
            trace.Add(arguments);
            return Task.FromResult(arguments[4] switch
            {
                "info" => "5",
                "cat" => "SELECT 3;",
                "list" => """<lists><list><entry kind="file"><name>report.sql</name></entry><entry kind="file"><name>../secret.sql</name></entry></list></lists>""",
                "log" => """<log><logentry revision="3"><author>Fixture</author><date>2026-01-01</date></logentry></log>""",
                _ => throw new InvalidOperationException("Unexpected client operation")
            });
        }
    }
    private sealed class MockGitHub(HttpClient client) : RepositoryInvestigationProvider
    {
        protected override HttpClient GitHubHttp => client;
    }
    private sealed class GitHubFixture(string sha) : HttpMessageHandler
    {
        public bool Link { get; set; }
        public List<string> Routes { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("api.github.com", request.RequestUri!.Host);
            var route = request.RequestUri.AbsolutePath;
            Routes.Add(route);
            object data = route switch
            {
                _ when route.Contains("/git/ref/", StringComparison.Ordinal) => new { @object = new { sha } },
                _ when route.Contains("/git/trees/", StringComparison.Ordinal) => new { truncated = false, tree = new[] { new { mode = Link ? "120000" : "100644", path = "approved/report.sql" },
                    new { mode = "100644", path = "private/secret.sql" } } },
                _ when route.EndsWith("/commits", StringComparison.Ordinal) => new[] { new { sha, commit = new { author = new { date = "2026-01-01", name = "Fixture" } } } },
                _ when route.EndsWith("/contents/approved/report.sql", StringComparison.Ordinal) =>
                    new { type = "file", encoding = "base64", size = 9, content = Convert.ToBase64String(Encoding.UTF8.GetBytes("SELECT 1;")) },
                _ => throw new InvalidOperationException("Unexpected route")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(data), Encoding.UTF8, "application/json") });
        }
    }
}
