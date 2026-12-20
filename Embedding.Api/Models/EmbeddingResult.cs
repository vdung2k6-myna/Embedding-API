using System.Text.Json.Serialization;

namespace Embedding.Api.Models;

/// <summary>
/// Represents a single embedding result with its metadata.
/// </summary>
public sealed record EmbeddingResult
{
    /// <summary>
    /// The embedding vector as an array of floats.
    /// </summary>
    [JsonPropertyName("embedding")]
    public required IReadOnlyList<float> Embedding { get; init; }

    /// <summary>
    /// The original content that was embedded.
    /// </summary>
    [JsonPropertyName("content")]
    public required string Content { get; init; }

    /// <summary>
    /// The estimated token count for the content.
    /// </summary>
    [JsonPropertyName("tokenCount")]
    public int TokenCount { get; init; }

    /// <summary>
    /// Optional section header metadata.
    /// </summary>
    [JsonPropertyName("sectionHeader")]
    public string? SectionHeader { get; init; }

    /// <summary>
    /// Optional chunk index metadata.
    /// </summary>
    [JsonPropertyName("chunkIndex")]
    public int? ChunkIndex { get; init; }

    /// <summary>
    /// Optional page numbers metadata.
    /// </summary>
    [JsonPropertyName("pageNumbers")]
    public IReadOnlyList<int>? PageNumbers { get; init; }
}
