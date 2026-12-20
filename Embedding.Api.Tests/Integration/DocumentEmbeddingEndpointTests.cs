using System.Net;
using System.Net.Http.Json;
using Embedding.Api.Models;
using FluentAssertions;
using Xunit;

namespace Embedding.Api.Tests.Integration;

[Collection("Sequential")]
public class DocumentEmbeddingEndpointTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public DocumentEmbeddingEndpointTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task CreateDocumentEmbedding_WithValidRequest_ReturnsEmbedding()
    {
        // Arrange
        var request = new CreateDocumentEmbeddingRequest
        {
            Content = "This is a sample document about artificial intelligence and machine learning."
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/embeddings/standard", request);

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
        firstEmbedding.Content.Should().Be(request.Content);
    }

    [Fact]
    public async Task CreateDocumentEmbedding_WithMetadata_ReturnsMetadataInResponse()
    {
        // Arrange
        var request = new CreateDocumentEmbeddingRequest
        {
            Content = "Document content here",
            SectionHeader = "Introduction",
            ChunkIndex = 0,
            PageNumbers = [1, 2]
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/embeddings/standard", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<EmbeddingResponse>();
        result.Should().NotBeNull();

        var firstEmbedding = result!.Embeddings.First();
        firstEmbedding.SectionHeader.Should().Be(request.SectionHeader);
        firstEmbedding.ChunkIndex.Should().Be(request.ChunkIndex);
        firstEmbedding.PageNumbers.Should().BeEquivalentTo(request.PageNumbers);
    }

    [Fact]
    public async Task CreateDocumentEmbedding_WithEmptyContent_Returns400()
    {
        // Arrange
        var request = new CreateDocumentEmbeddingRequest
        {
            Content = ""
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/embeddings/standard", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        error!.Error.Should().Be("Document content is required");
    }

    [Fact]
    public async Task CreateDocumentEmbedding_WithWhitespaceContent_Returns400()
    {
        // Arrange
        var request = new CreateDocumentEmbeddingRequest
        {
            Content = "   "
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/embeddings/standard", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CreateDocumentEmbedding_ValidRequest_ReturnsEmbedding()
    {
        // Arrange
        var request = new CreateDocumentEmbeddingRequest
        {
            Content = "Document content test"
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/embeddings/standard", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<EmbeddingResponse>();
        result.Should().NotBeNull();
        result.Embeddings.Should().NotBeEmpty();
    }

    [Fact]
    public async Task CreateDocumentEmbedding_DefaultTimeout_Works()
    {
        // Arrange - no timeout specified, should use default
        var request = new CreateDocumentEmbeddingRequest
        {
            Content = "Default timeout test document"
        };

        // Act
        var response = await _client.PostAsJsonAsync("/api/embeddings/standard", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<EmbeddingResponse>();
        result.Should().NotBeNull();
        result.Embeddings.Should().NotBeEmpty();
    }
}
