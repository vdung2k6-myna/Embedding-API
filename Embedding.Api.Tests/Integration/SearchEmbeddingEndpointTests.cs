using System.Net;
using System.Net.Http.Json;
using AzureOpenAiRateLimiting.Core.Models;
using Embedding.Api.Models;
using FluentAssertions;
using Xunit;

namespace Embedding.Api.Tests.Integration;

[Collection("Sequential")]
public class SearchEmbeddingEndpointTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public SearchEmbeddingEndpointTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task CreateSearchEmbedding_WithValidRequest_ReturnsEmbedding()
    {
        // Arrange
        var request = new CreateSearchEmbeddingRequest
        {
            Text = "how to reset password"
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/embeddings/urgent", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<EmbeddingResponse>();
        result.Should().NotBeNull();
        result.Embeddings.Should().NotBeEmpty();
        result.ProcessingTimeMs.Should().BeGreaterThan(0);
        result.TotalChunks.Should().Be(1);
        result.CompletedChunks.Should().Be(1);

        // Verify embedding vector exists
        var firstEmbedding = result.Embeddings.First();
        firstEmbedding.Embedding.Should().NotBeEmpty();
        firstEmbedding.Content.Should().Be(request.Text);
        firstEmbedding.TokenCount.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task CreateSearchEmbedding_WithCustomTimeout_ReturnsEmbedding()
    {
        // Arrange
        var request = new CreateSearchEmbeddingRequest
        {
            Text = "deep learning",
            TimeoutSeconds = 60
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/embeddings/urgent", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<EmbeddingResponse>();
        result.Should().NotBeNull();
    }

    [Fact]
    public async Task CreateSearchEmbedding_WithEmptyText_Returns400()
    {
        // Arrange
        var request = new CreateSearchEmbeddingRequest
        {
            Text = ""
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/embeddings/urgent", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        error!.Error.Should().Be("Search text is required");
    }

    [Fact]
    public async Task CreateSearchEmbedding_WithWhitespaceText_Returns400()
    {
        // Arrange
        var request = new CreateSearchEmbeddingRequest
        {
            Text = "   "
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/embeddings/urgent", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CreateSearchEmbedding_ValidRequest_ReturnsEmbedding()
    {
        // Arrange
        var request = new CreateSearchEmbeddingRequest
        {
            Text = "search query test"
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/embeddings/urgent", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<EmbeddingResponse>();
        result.Should().NotBeNull();
        result.Embeddings.Should().NotBeEmpty();
    }

    [Fact]
    public async Task CreateSearchEmbedding_DefaultTimeout_Works()
    {
        // Arrange - no timeout specified, should use default
        var request = new CreateSearchEmbeddingRequest
        {
            Text = "default timeout test"
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/embeddings/urgent", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<EmbeddingResponse>();
        result.Should().NotBeNull();
        result.Embeddings.Should().NotBeEmpty();
    }
}
