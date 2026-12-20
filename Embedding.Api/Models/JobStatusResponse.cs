using AzureOpenAiRateLimiting.Core.Models;
using System.Text.Json.Serialization;

namespace Embedding.Api.Models;

/// <summary>
/// Response model for job status queries.
/// </summary>
public sealed record JobStatusResponse
{
    /// <summary>
    /// The unique job identifier.
    /// </summary>
    [JsonPropertyName("jobId")]
    public required string JobId { get; init; }

    /// <summary>
    /// Current state of the job (Pending, Running, Paused, Completed, Failed).
    /// </summary>
    [JsonPropertyName("state")]
    public required JobState State { get; init; }

    /// <summary>
    /// Total number of chunks to process.
    /// </summary>
    [JsonPropertyName("totalChunks")]
    public int TotalChunks { get; init; }

    /// <summary>
    /// Number of chunks completed so far.
    /// </summary>
    [JsonPropertyName("completedChunks")]
    public int CompletedChunks { get; init; }

    /// <summary>
    /// Progress percentage (0-100).
    /// </summary>
    [JsonPropertyName("progressPercentage")]
    public double ProgressPercentage { get; init; }

    /// <summary>
    /// When the job was created.
    /// </summary>
    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; init; }

    /// <summary>
    /// When the job started (null if not started yet).
    /// </summary>
    [JsonPropertyName("startedAt")]
    public DateTime? StartedAt { get; init; }

    /// <summary>
    /// Estimated completion time (null if not available).
    /// </summary>
    [JsonPropertyName("estimatedCompletionAt")]
    public DateTime? EstimatedCompletionAt { get; init; }

    /// <summary>
    /// Error message if job failed.
    /// </summary>
    [JsonPropertyName("errorMessage")]
    public string? ErrorMessage { get; init; }
}
