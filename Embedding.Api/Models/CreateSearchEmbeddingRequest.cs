using System.Text.Json.Serialization;

namespace Embedding.Api.Models;

/// <summary>
/// Request model for generating embeddings from search text.
/// Uses Urgent pipeline (high priority, preempts standard jobs, fails immediately on timeout).
/// </summary>
public sealed record CreateSearchEmbeddingRequest
{
    /// <summary>
    /// The search text to generate embeddings for.
    /// </summary>
    [JsonPropertyName("text")]
    public required string Text { get; init; }

    /// <summary>
    /// Optional timeout in seconds for the embedding generation. Default: 30 seconds.
    /// </summary>
    [JsonPropertyName("timeoutSeconds")]
    public int? TimeoutSeconds { get; init; } = 30;
}
