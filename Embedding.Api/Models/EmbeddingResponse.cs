using System.Text.Json.Serialization;

namespace Embedding.Api.Models;

/// <summary>
/// Response model for embedding generation requests.
/// </summary>
public sealed record EmbeddingResponse
{
    /// <summary>
    /// The list of embeddings generated for the input.
    /// </summary>
    [JsonPropertyName("embeddings")]
    public required IReadOnlyList<EmbeddingResult> Embeddings { get; init; }

    /// <summary>
    /// The processing time in milliseconds.
    /// </summary>
    [JsonPropertyName("processingTimeMs")]
    public long ProcessingTimeMs { get; init; }

    /// <summary>
    /// Total number of chunks processed.
    /// </summary>
    [JsonPropertyName("totalChunks")]
    public int TotalChunks { get; init; }

    /// <summary>
    /// Number of chunks successfully embedded.
    /// </summary>
    [JsonPropertyName("completedChunks")]
    public int CompletedChunks { get; init; }
}
