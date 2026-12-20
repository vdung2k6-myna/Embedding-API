using System.Text.Json.Serialization;

namespace Embedding.Api.Models;

/// <summary>
/// Request model for urgent embedding jobs with high priority and deadline.
/// </summary>
public sealed record CreateUrgentEmbeddingRequest
{
    /// <summary>
    /// The chunks of text to generate embeddings for.
    /// </summary>
    [JsonPropertyName("chunks")]
    public required IReadOnlyList<string> Chunks { get; init; }

    /// <summary>
    /// Timeout in seconds for the embedding generation. Default: 30 seconds.
    /// </summary>
    [JsonPropertyName("timeoutSeconds")]
    public int TimeoutSeconds { get; init; } = 30;
}
