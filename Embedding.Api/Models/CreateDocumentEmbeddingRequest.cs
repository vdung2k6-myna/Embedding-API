using System.Text.Json.Serialization;

namespace Embedding.Api.Models;

/// <summary>
/// Request model for generating embeddings from document content.
/// Uses Standard pipeline (shared capacity, preemptible).
/// For high priority, use POST /api/embeddings/urgent.
/// </summary>
public sealed record CreateDocumentEmbeddingRequest
{
    /// <summary>
    /// The document content to generate embeddings for.
    /// </summary>
    [JsonPropertyName("content")]
    public required string Content { get; init; }

    /// <summary>
    /// Optional section header for the document chunk.
    /// </summary>
    [JsonPropertyName("sectionHeader")]
    public string? SectionHeader { get; init; }

    /// <summary>
    /// Optional index of the chunk within the document.
    /// </summary>
    [JsonPropertyName("chunkIndex")]
    public int? ChunkIndex { get; init; }

    /// <summary>
    /// Optional page numbers associated with this chunk.
    /// </summary>
    [JsonPropertyName("pageNumbers")]
    public IReadOnlyList<int>? PageNumbers { get; init; }

    /// <summary>
    /// Optional timeout in seconds for the embedding generation. Default: 60 seconds.
    /// </summary>
    [JsonPropertyName("timeoutSeconds")]
    public int? TimeoutSeconds { get; init; } = 60;
}
