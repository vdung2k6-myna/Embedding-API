using System.Net;
using System.Net.Http.Json;
using AzureOpenAiRateLimiting.Core.Services;
using FluentAssertions;
using Moq;
using Xunit;

namespace Embedding.Api.Tests.Integration;

public class HealthEndpointTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public HealthEndpointTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task HealthCheck_WhenConfigured_Returns200AndHealthyStatus()
    {
        // Arrange - factory is already configured with valid test settings

        // Act
        var response = await _client.GetAsync("/api/embedding/health");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<HealthResponse>();
        result.Should().NotBeNull();
        result!.Status.Should().Be("healthy");
    }
}

public record HealthResponse
{
    public string Status { get; set; } = string.Empty;
}
