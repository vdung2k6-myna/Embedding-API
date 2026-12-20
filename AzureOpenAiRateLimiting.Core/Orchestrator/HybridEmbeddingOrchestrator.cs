using System.Diagnostics;
using AzureOpenAiRateLimiting.Core.Models;
using AzureOpenAiRateLimiting.Core.Services;
using AzureOpenAiRateLimiting.Core.Telemetry;
using Hangfire;
using Microsoft.Extensions.Logging;

namespace AzureOpenAiRateLimiting.Core.Orchestrator;

/// <summary>
/// Unified orchestrator that routes jobs to appropriate subsystem based on job type.
/// - Urgent jobs: Routed to UrgentPipeline (high priority, preempts standard jobs, eager cancellation)
/// - Standard jobs: Routed to StandardPipeline (shared capacity, preemptible)
/// - Background jobs: Routed to Hangfire (persistent, resumable)
/// </summary>
public class HybridEmbeddingOrchestrator : IEmbeddingOrchestrator
{
    private readonly UrgentPipeline _urgentPipeline;
    private readonly StandardPipeline _standardPipeline;
    private readonly PreemptionManager _preemptionManager;
    private readonly IJobStateStore _jobStateStore;
    private readonly IBackgroundJobClient _backgroundJobClient;
    private readonly ILogger<HybridEmbeddingOrchestrator> _logger;

    public HybridEmbeddingOrchestrator(
        UrgentPipeline urgentPipeline,
        StandardPipeline standardPipeline,
        PreemptionManager preemptionManager,
        IJobStateStore jobStateStore,
        IBackgroundJobClient backgroundJobClient,
        ILogger<HybridEmbeddingOrchestrator> logger)
    {
        _urgentPipeline = urgentPipeline;
        _standardPipeline = standardPipeline;
        _preemptionManager = preemptionManager;
        _jobStateStore = jobStateStore;
        _backgroundJobClient = backgroundJobClient;
        _logger = logger;
    }

    /// <summary>
    /// Submits an Urgent job with high priority and deadline enforcement.
    /// Triggers preemption of Standard and Background jobs.
    /// </summary>
    public async Task<IReadOnlyList<EmbeddedChunk>> SubmitUrgentAsync(
        IReadOnlyList<DocumentChunk> chunks,
        TimeSpan deadline,
        CancellationToken cancellationToken = default)
    {
        using var activity = AzureOpenAiRateLimiting.Core.Telemetry.Telemetry.Orchestrator.StartActivity("Orchestrator.SubmitUrgent");
        activity?.SetJobTags("urgent", chunks.Count);
        activity?.SetDeadlineTags(deadline);

        _logger.LogInformation(
            "Submitting Urgent job with {ChunkCount} chunks, deadline {DeadlineMs}ms",
            chunks.Count, deadline.TotalMilliseconds);

        try
        {
            // Reserve capacity and trigger preemption
            using var reservation = _preemptionManager.ReserveUrgentCapacity();

            var result = await _urgentPipeline.ExecuteAsync(chunks, deadline, cancellationToken);
            activity?.SetStatus(ActivityStatusCode.Ok);
            return result;
        }
        catch (TimeoutException)
        {
            activity?.SetErrorStatus("Timeout");
            throw;
        }
        catch (PreemptionException)
        {
            activity?.SetErrorStatus("Preempted");
            throw;
        }
    }

    /// <summary>
    /// Submits a Standard job with shared capacity and preemption support.
    /// </summary>
    public async Task<IReadOnlyList<EmbeddedChunk>> SubmitStandardAsync(
        IReadOnlyList<DocumentChunk> chunks,
        TimeSpan deadline,
        CancellationToken cancellationToken = default)
    {
        // Get preemption token before starting activity
        var preemptionToken = _preemptionManager.PreemptionToken;

        using var activity = AzureOpenAiRateLimiting.Core.Telemetry.Telemetry.Orchestrator.StartActivity("Orchestrator.SubmitStandard");
        activity?.SetJobTags("standard", chunks.Count);
        activity?.SetDeadlineTags(deadline);
        activity?.SetTag("preemption_token.active", preemptionToken.IsCancellationRequested);

        _logger.LogInformation(
            "Submitting Standard job with {ChunkCount} chunks, deadline {DeadlineMs}ms",
            chunks.Count, deadline.TotalMilliseconds);

        try
        {
            var result = await _standardPipeline.ExecuteAsync(
                chunks, deadline, preemptionToken, cancellationToken);
            activity?.SetStatus(ActivityStatusCode.Ok);
            return result;
        }
        catch (TimeoutException)
        {
            activity?.SetErrorStatus("Timeout");
            throw;
        }
        catch (PreemptionException)
        {
            activity?.SetErrorStatus("Preempted");
            throw;
        }
    }

    /// <summary>
    /// Submits a Background job with persistence and resume capability.
    /// Returns immediately with a job ID for polling.
    /// </summary>
    public async Task<string> SubmitBackgroundAsync(
        IReadOnlyList<DocumentChunk> chunks,
        CancellationToken cancellationToken = default)
    {
        using var activity = AzureOpenAiRateLimiting.Core.Telemetry.Telemetry.Orchestrator.StartActivity("Orchestrator.SubmitBackground");
        activity?.SetJobTags("background", chunks.Count);

        _logger.LogInformation(
            "Submitting Background job with {ChunkCount} chunks",
            chunks.Count);

        try
        {
            // Create job state in database
            var jobId = await _jobStateStore.CreateAsync(chunks, cancellationToken);
            activity?.SetTag("job.id", jobId);

            // Enqueue to Hangfire
            _backgroundJobClient.Enqueue<BackgroundEmbeddingJob>(
                job => job.ExecuteAsync(jobId, null!));

            _logger.LogInformation(
                "Background job {JobId} enqueued to Hangfire",
                jobId);

            activity?.SetStatus(ActivityStatusCode.Ok);
            return jobId;
        }
        catch (Exception)
        {
            activity?.SetErrorStatus("Failed to submit background job");
            throw;
        }
    }

    /// <summary>
    /// Gets the status of any job (Urgent, Standard, or Background).
    /// </summary>
    public async Task<JobStatus?> GetJobStatusAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        // Try to get status from database (Background jobs)
        var dbStatus = await _jobStateStore.GetStatusAsync(jobId, cancellationToken);
        if (dbStatus != null)
        {
            return new JobStatus
            {
                Id = dbStatus.JobId,
                State = dbStatus.State,
                TotalChunks = dbStatus.TotalChunks,
                CompletedChunks = dbStatus.CompletedChunks,
                ProgressPercentage = dbStatus.ProgressPercentage,
                CreatedAt = dbStatus.CreatedAt,
                StartedAt = dbStatus.StartedAt,
                EstimatedCompletionAt = dbStatus.EstimatedCompletionAt
            };
        }

        // Note: Urgent/Standard jobs are in-memory and don't support status polling
        // They complete synchronously before returning
        return null;
    }

    /// <summary>
    /// Gets the results of a completed job.
    /// </summary>
    public async Task<IReadOnlyList<EmbeddedChunk>?> GetJobResultsAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        // Try to get results from database
        var results = await _jobStateStore.GetResultsAsync(jobId, cancellationToken);
        return results;
    }

    /// <summary>
    /// Retries a failed job (creates a new Background job with the same chunks).
    /// </summary>
    public async Task<string> RetryJobAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        // Get the failed job state
        var state = await _jobStateStore.GetAsync(jobId, cancellationToken);
        if (state == null)
        {
            throw new InvalidOperationException($"Job {jobId} not found");
        }

        if (state.State != JobState.Failed)
        {
            throw new InvalidOperationException($"Job {jobId} is not in Failed state");
        }

        _logger.LogInformation(
            "Retrying failed job {OldJobId} - creating new job",
            jobId);

        // Create new job with pending chunks
        var newJobId = await _jobStateStore.CreateAsync(
            state.PendingChunks, cancellationToken);

        // Enqueue to Hangfire
        _backgroundJobClient.Enqueue<BackgroundEmbeddingJob>(
            job => job.ExecuteAsync(newJobId, null!));

        return newJobId;
    }

    /// <summary>
    /// Lists failed jobs with pagination.
    /// </summary>
    public Task<IReadOnlyList<FailedJobInfo>> GetFailedJobsAsync(
        int page = 0,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        // TODO: Implement pagination support in IJobStateStore
        // For now, return empty list
        return Task.FromResult<IReadOnlyList<FailedJobInfo>>(new List<FailedJobInfo>());
    }
}

/// <summary>
/// Status information for a job.
/// </summary>
public sealed class JobStatus
{
    public required string Id { get; set; }
    public required JobState State { get; set; }
    public int TotalChunks { get; set; }
    public int CompletedChunks { get; set; }
    public double ProgressPercentage { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? EstimatedCompletionAt { get; set; }
}

/// <summary>
/// Information about a failed job for the failed jobs list.
/// </summary>
public sealed class FailedJobInfo
{
    public required string Id { get; set; }
    public required JobType Type { get; set; }
    public DateTime FailedAt { get; set; }
    public required string FailureReason { get; set; }
    public string? ErrorMessage { get; set; }
    public int TotalChunks { get; set; }
    public int FailedChunks { get; set; }
    public bool CanRetry { get; set; }
}

/// <summary>
/// Job types supported by the orchestrator.
/// </summary>
public enum JobType
{
    Urgent,
    Standard,
    Background
}

/// <summary>
/// Interface for the hybrid orchestrator.
/// </summary>
public interface IEmbeddingOrchestrator
{
    Task<IReadOnlyList<EmbeddedChunk>> SubmitUrgentAsync(
        IReadOnlyList<DocumentChunk> chunks,
        TimeSpan deadline,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EmbeddedChunk>> SubmitStandardAsync(
        IReadOnlyList<DocumentChunk> chunks,
        TimeSpan deadline,
        CancellationToken cancellationToken = default);

    Task<string> SubmitBackgroundAsync(
        IReadOnlyList<DocumentChunk> chunks,
        CancellationToken cancellationToken = default);

    Task<JobStatus?> GetJobStatusAsync(
        string jobId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EmbeddedChunk>?> GetJobResultsAsync(
        string jobId,
        CancellationToken cancellationToken = default);

    Task<string> RetryJobAsync(
        string jobId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<FailedJobInfo>> GetFailedJobsAsync(
        int page = 0,
        int pageSize = 50,
        CancellationToken cancellationToken = default);
}
