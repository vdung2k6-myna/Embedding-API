using System.Text.Json.Serialization;

namespace Embedding.Api.Models;

/// <summary>
/// Response model when creating a background job.
/// </summary>
public sealed record CreateJobResponse
{
    /// <summary>
    /// The unique job identifier.
    /// </summary>
    [JsonPropertyName("jobId")]
    public required string JobId { get; init; }

    /// <summary>
    /// URL to check job status.
    /// </summary>
    [JsonPropertyName("statusUrl")]
    public required string StatusUrl { get; init; }

    /// <summary>
    /// Current state of the job.
    /// </summary>
    [JsonPropertyName("state")]
    public required string State { get; init; }
}
