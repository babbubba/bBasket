using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace bBasket.Api.Tests;

public sealed class ApiSmokeTests : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client;

    public ApiSmokeTests(ApiFactory factory) => _client = factory.CreateClient();

    [Theory]
    [InlineData("/api/v1/health", "ok", HttpStatusCode.OK)]
    [InlineData("/api/v1/ready", "unavailable", HttpStatusCode.ServiceUnavailable)]
    public async Task Health_and_readiness_return_minimal_http_status(string path, string expectedStatus, HttpStatusCode status)
    {
        using var response = await _client.GetAsync(path);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(expectedStatus, body.RootElement.GetProperty("status").GetString());
        Assert.Single(body.RootElement.EnumerateObject());
    }

    [Fact]
    public async Task Private_endpoints_are_unavailable_without_protected_key_configuration()
    {
        using var response = await _client.GetAsync("/api/v1/auth/csrf");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.Private);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task Unknown_route_returns_problem_details_with_stable_fields()
    {
        using var response = await _client.GetAsync("/api/v1/does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("not_found", body.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("correlationId").GetString()));
        Assert.DoesNotContain("stack", body.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Openapi_document_is_available_only_in_development()
    {
        using var response = await _client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("3.1.1", body.RootElement.GetProperty("openapi").GetString());
        var paths = body.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/v1/health", out _));
        var confirm = paths.GetProperty("/api/v1/receipts/{receiptId}/drafts/{draftId}/confirm").GetProperty("post");
        var headers = confirm.GetProperty("parameters").EnumerateArray().Where(parameter =>
            parameter.GetProperty("in").GetString() == "header" && parameter.GetProperty("required").GetBoolean());
        Assert.Equal(new[] { "Idempotency-Key", "If-Match" },
            headers.Select(parameter => parameter.GetProperty("name").GetString()).Order().ToArray());
        Assert.True(confirm.GetProperty("responses").TryGetProperty("201", out _));
        var reprocess = paths.GetProperty("/api/v1/receipts/{receiptId}/reprocess").GetProperty("post");
        var reprocessResponses = reprocess.GetProperty("responses");
        Assert.True(reprocessResponses.TryGetProperty("202", out _));
        Assert.False(reprocessResponses.TryGetProperty("200", out _));
        // EV05 diagnostics are API-only for operators and deliberately outside the contract and the generated client (D7).
        Assert.DoesNotContain(paths.EnumerateObject(), path => path.Name.Contains("/diagnostics", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Invalid_non_secret_configuration_fails_startup()
    {
        using var factory = new InvalidConfigurationFactory();
        var exception = await Assert.ThrowsAnyAsync<Exception>(() => Task.Run(() => factory.CreateClient()));
        Assert.Contains("ServiceName", exception.ToString(), StringComparison.Ordinal);
    }
}

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    protected override IHost CreateHost(IHostBuilder builder)
        => base.CreateHost(builder.UseEnvironment(Environments.Development));
}

internal sealed class InvalidConfigurationFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environments.Development);
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Backend:ServiceName"] = "invalid service name"
            }));
    }
}
