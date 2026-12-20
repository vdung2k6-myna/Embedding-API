namespace AzureOpenAiRateLimiting.Core.Models;

/// <summary>
/// Represents a chunk of document text for embedding generation.
/// </summary>
public record DocumentChunk
{
    public required string Content { get; init; }
    public string? SectionHeader { get; init; }
    public int ChunkIndex { get; init; }
    public IReadOnlyList<int> PageNumbers { get; init; } = [];
    public int TokenCount { get; init; }
}

/// <summary>
/// Represents a chunk with its generated embedding.
/// </summary>
public sealed record EmbeddedChunk : DocumentChunk
{
    public string? ChunkId { get; init; }
    public required ReadOnlyMemory<float> Embedding { get; init; }
}
