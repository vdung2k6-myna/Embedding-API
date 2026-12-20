namespace AzureOpenAiRateLimiting.Core.Models;

/// <summary>
/// States for background embedding jobs.
/// </summary>
public enum JobState
{
    Pending,
    Running,
    Paused,
    Completed,
    Failed
}

/// <summary>
/// Represents a batch of chunks ready for embedding.
/// </summary>
public sealed class ChunkBatch
{
    /// <summary>
    /// Unique identifier for the batch.
    /// </summary>
    public string BatchId { get; init; } = Guid.NewGuid().ToString();

    /// <summary>
    /// The chunks in this batch.
    /// </summary>
    public List<BatchChunk> Chunks { get; init; } = new();

    /// <summary>
    /// Total token count in this batch.
    /// </summary>
    public int TotalTokens { get; set; }

    /// <summary>
    /// Timestamp when this batch was created.
    /// </summary>
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// Represents a single chunk within a batch.
/// </summary>
public sealed class BatchChunk
{
    /// <summary>
    /// Unique identifier for the chunk.
    /// </summary>
    public required string ChunkId { get; init; }

    /// <summary>
    /// The content to be embedded.
    /// </summary>
    public required string Content { get; init; }

    /// <summary>
    /// Number of tokens in the chunk.
    /// </summary>
    public required int TokenCount { get; init; }

    /// <summary>
    /// Job identifier for tracking.
    /// </summary>
    public string? JobId { get; init; }

    /// <summary>
    /// Section header if applicable.
    /// </summary>
    public string? SectionHeader { get; init; }

    /// <summary>
    /// Page numbers if applicable.
    /// </summary>
    public List<int>? PageNumbers { get; init; }

    /// <summary>
    /// Cancellation token for the job that submitted this chunk.
    /// </summary>
    public CancellationToken JobCancellationToken { get; init; } = CancellationToken.None;
}
