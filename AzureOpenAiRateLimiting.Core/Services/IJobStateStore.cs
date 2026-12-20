using AzureOpenAiRateLimiting.Core.Models;
using AzureOpenAiRateLimiting.Core.Orchestrator;

namespace AzureOpenAiRateLimiting.Core.Services;

/// <summary>
/// Interface for persisting Background job state to enable resume capability.
/// </summary>
public interface IJobStateStore
{
    /// <summary>
    /// Creates a new background job state entry.
    /// </summary>
    /// <param name="chunks">The chunks to be processed</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>The created job ID</returns>
    Task<string> CreateAsync(
        IReadOnlyList<DocumentChunk> chunks,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the current job state.
    /// </summary>
    /// <param name="state">The job state to save</param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task SaveAsync(
        BackgroundJobState state,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the job state by ID.
    /// Returns null if not found.
    /// </summary>
    /// <param name="jobId">The job ID</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>The job state or null</returns>
    Task<BackgroundJobState?> GetAsync(
        string jobId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks a job as completed with results.
    /// </summary>
    /// <param name="jobId">The job ID</param>
    /// <param name="results">The completed embeddings</param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task MarkCompleteAsync(
        string jobId,
        IReadOnlyList<EmbeddedChunk> results,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the status of a job.
    /// </summary>
    /// <param name="jobId">The job ID</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>The job status</returns>
    Task<JobStatusInfo?> GetStatusAsync(
        string jobId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the results of a completed job.
    /// Returns null if job not found or not completed.
    /// </summary>
    /// <param name="jobId">The job ID</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>The job results or null</returns>
    Task<IReadOnlyList<EmbeddedChunk>?> GetResultsAsync(
        string jobId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes old completed jobs.
    /// </summary>
    /// <param name="olderThan">Delete jobs completed before this time</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Number of deleted jobs</returns>
    Task<int> CleanupOldJobsAsync(
        TimeSpan olderThan,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// State information for a background job.
/// </summary>
public sealed class BackgroundJobState
{
    public required string JobId { get; set; }
    public JobState State { get; set; } = JobState.Pending;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    public int TotalChunks { get; set; }
    public int CompletedChunks { get; set; }
    public int FailedChunks { get; set; }

    /// <summary>
    /// Chunks remaining to be processed.
    /// </summary>
    public required List<DocumentChunk> PendingChunks { get; set; }

    /// <summary>
    /// Already completed results (for resume capability).
    /// </summary>
    public List<EmbeddedChunk>? CompletedResults { get; set; }

    public string? FailureReason { get; set; }
}

/// <summary>
/// Status information for a background job.
/// </summary>
public sealed class JobStatusInfo
{
    public required string JobId { get; set; }
    public required JobState State { get; set; }
    public int TotalChunks { get; set; }
    public int CompletedChunks { get; set; }
    public double ProgressPercentage => TotalChunks > 0
        ? (CompletedChunks * 100.0) / TotalChunks
        : 0;
    public DateTime CreatedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? EstimatedCompletionAt { get; set; }
}
