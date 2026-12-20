using System.Diagnostics;
using AzureOpenAiRateLimiting.Core.Configuration;
using AzureOpenAiRateLimiting.Core.Models;
using AzureOpenAiRateLimiting.Core.RateLimiting;
using AzureOpenAiRateLimiting.Core.Services;
using AzureOpenAiRateLimiting.Core.Telemetry;
using Hangfire;
using Hangfire.Server;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AzureOpenAiRateLimiting.Core.Orchestrator;

/// <summary>
/// Hangfire background job for processing embedding jobs with persistence and resume support.
/// Supports cooperative cancellation via PerformContext.CancellationToken.
/// Saves checkpoints every 100 chunks to enable resume after interruption.
/// </summary>
public class BackgroundEmbeddingJob
{
    private readonly IAzureOpenAiEmbeddingService _embeddingService;
    private readonly IJobStateStore _jobStateStore;
    private readonly IRateLimiter _rateLimiter;
    private readonly ILogger<BackgroundEmbeddingJob> _logger;
    private readonly RateLimitOptions _options;

    public BackgroundEmbeddingJob(
        IAzureOpenAiEmbeddingService embeddingService,
        IJobStateStore jobStateStore,
        IRateLimiter rateLimiter,
        ILogger<BackgroundEmbeddingJob> logger,
        IOptions<RateLimitOptions> options)
    {
        _embeddingService = embeddingService;
        _jobStateStore = jobStateStore;
        _rateLimiter = rateLimiter;
        _logger = logger;
        _options = options.Value;
    }

    /// <summary>
    /// Executes the background embedding job.
    /// Supports resume from saved state if job was previously interrupted.
    /// </summary>
    /// <param name="jobId">The unique job identifier</param>
    /// <param name="context">Hangfire perform context for cancellation</param>
    [Queue("background")]
    [AutomaticRetry(Attempts = 3, DelaysInSeconds = new[] { 60, 300, 600 })]
    public async Task ExecuteAsync(string jobId, PerformContext context)
    {
        using var activity = AzureOpenAiRateLimiting.Core.Telemetry.Telemetry.Background.StartActivity("BackgroundJob.Execute");
        activity?.SetTag("job.type", "background");
        activity?.SetTag("job.id", jobId);

        var cancellationToken = context.CancellationToken.ShutdownToken;

        using (_logger.BeginScope(new Dictionary<string, object>
        {
            ["JobId"] = jobId,
            ["Pipeline"] = "background"
        }))
        {
            _logger.LogInformation(
                "Background job {JobId} starting execution",
                jobId);

        // Load saved state (for resume) or create new
        var state = await _jobStateStore.GetAsync(jobId, cancellationToken);
        if (state == null)
        {
            _logger.LogError("Background job {JobId} state not found", jobId);
            throw new InvalidOperationException($"Job state not found for {jobId}");
        }

        // Update state to Running
        state.State = JobState.Running;
        state.StartedAt ??= DateTime.UtcNow;
        await _jobStateStore.SaveAsync(state, cancellationToken);

        try
        {
            // Get pending chunks (either from resume or initial)
            var pendingChunks = state.PendingChunks;
            var allResults = state.CompletedResults?.ToList() ?? new List<EmbeddedChunk>();
            var processedCount = state.CompletedChunks;
            var totalChunks = state.TotalChunks;

            activity?.SetTag("job.chunks.total", totalChunks);
            activity?.SetTag("job.chunks.pending", pendingChunks.Count);
            activity?.SetTag("job.chunks.completed", processedCount);

            _logger.LogInformation(
                "Background job {JobId} resuming with {Pending} pending chunks, {Completed} already completed",
                jobId, pendingChunks.Count, processedCount);

            // Process chunks in batches using configured batch size
            var batchSize = _options.BatchSize;
            var checkpointInterval = _options.CheckpointInterval;
            var chunkBuffer = new List<DocumentChunk>();

            foreach (var chunk in pendingChunks)
            {
                // Check for cancellation
                if (cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning(
                        "Background job {JobId} cancelled at chunk {ChunkIndex}",
                        jobId, processedCount);

                    // Save state before exiting
                    state.State = JobState.Paused;
                    state.PendingChunks = pendingChunks.Skip(processedCount).ToList();
                    state.CompletedResults = allResults;
                    await _jobStateStore.SaveAsync(state, cancellationToken);

                    cancellationToken.ThrowIfCancellationRequested();
                }

                // Add to batch
                chunkBuffer.Add(chunk);

                // Process batch when full
                if (chunkBuffer.Count >= batchSize)
                {
                    var embeddings = await ProcessBatchAsync(
                        jobId, chunkBuffer, cancellationToken);
                    allResults.AddRange(embeddings);
                    processedCount += chunkBuffer.Count;
                    chunkBuffer.Clear();

                    // Emit progress events at milestones (25%, 50%, 75%, 100%)
                    var percentage = totalChunks > 0 ? (100 * processedCount / totalChunks) : 0;
                    if (percentage is 25 or 50 or 75 || processedCount == totalChunks)
                    {
                        Activity.Current?.AddProgressEvent(processedCount, totalChunks);
                    }

                    // Periodic checkpoint save using configured interval
                    if (processedCount % checkpointInterval == 0)
                    {
                        await SaveCheckpointAsync(
                            jobId, state, pendingChunks, allResults, processedCount, cancellationToken);
                    }
                }
            }

            // Process remaining chunks in buffer
            if (chunkBuffer.Count > 0)
            {
                var embeddings = await ProcessBatchAsync(
                    jobId, chunkBuffer, cancellationToken);
                allResults.AddRange(embeddings);
                processedCount += chunkBuffer.Count;
            }

            // Mark job as completed
            await _jobStateStore.MarkCompleteAsync(jobId, allResults, cancellationToken);

            // Final progress event (100%)
            Activity.Current?.AddProgressEvent(processedCount, totalChunks);
            activity?.SetTag("job.chunks.completed", processedCount);
            activity?.SetStatus(ActivityStatusCode.Ok);

            _logger.LogInformation(
                "Background job {JobId} completed successfully with {Count} embeddings",
                jobId, allResults.Count);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Background job {JobId} was cancelled", jobId);
            activity?.SetErrorStatus("Cancelled");
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Background job {JobId} failed", jobId);

            // Update state to Failed
            state.State = JobState.Failed;
            state.FailureReason = ex.Message;
            await _jobStateStore.SaveAsync(state, cancellationToken);

            activity?.SetErrorStatus(ex.Message);
            throw;
        }
        }
    }

    private async Task<IReadOnlyList<EmbeddedChunk>> ProcessBatchAsync(
        string jobId,
        List<DocumentChunk> chunks,
        CancellationToken cancellationToken)
    {
        try
        {
            // Calculate total tokens for rate limiting
            var totalTokens = chunks.Sum(c => c.TokenCount);

            // Acquire rate limit lease before calling Azure
            _logger.LogDebug(
                "Background job {JobId} acquiring rate limit lease for {TokenCount} tokens",
                jobId, totalTokens);

            var waitTime = await _rateLimiter.AcquireAsync(totalTokens, cancellationToken);

            if (waitTime > TimeSpan.Zero)
            {
                _logger.LogDebug(
                    "Background job {JobId} waited {WaitMs}ms for rate limit lease",
                    jobId, waitTime.TotalMilliseconds);
            }

            var embeddings = await _embeddingService.GenerateEmbeddingsAsync(
                chunks, cancellationToken);

            _logger.LogDebug(
                "Background job {JobId} processed batch of {Count} chunks",
                jobId, chunks.Count);

            return embeddings;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Background job {JobId} failed to process batch",
                jobId);
            throw;
        }
    }

    private async Task SaveCheckpointAsync(
        string jobId,
        BackgroundJobState state,
        List<DocumentChunk> allChunks,
        List<EmbeddedChunk> results,
        int processedCount,
        CancellationToken cancellationToken)
    {
        state.CompletedChunks = processedCount;
        state.PendingChunks = allChunks.Skip(processedCount).ToList();
        state.CompletedResults = results;

        await _jobStateStore.SaveAsync(state, cancellationToken);

        _logger.LogInformation(
            "Background job {JobId} checkpoint saved: {Completed}/{Total} chunks complete",
            jobId, processedCount, state.TotalChunks);
    }
}
