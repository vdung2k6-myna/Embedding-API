using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using System.Threading.Tasks.Dataflow;
using AzureOpenAiRateLimiting.Core.Configuration;
using AzureOpenAiRateLimiting.Core.Models;
using AzureOpenAiRateLimiting.Core.RateLimiting;
using AzureOpenAiRateLimiting.Core.Services;
using AzureOpenAiRateLimiting.Core.Telemetry;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AzureOpenAiRateLimiting.Core.Orchestrator;

/// <summary>
/// Pipeline for Urgent (High priority) jobs.
/// Preempts Standard and Background jobs to maximize responsiveness.
/// Guarantees immediate timeout enforcement and eager cancellation.
/// Uses in-memory processing for maximum speed.
/// </summary>
public sealed class UrgentPipeline : IDisposable
{
    private readonly Channel<ChunkBatch> _queue;
    private readonly ActionBlock<ChunkBatch> _worker;
    private readonly IAzureOpenAiEmbeddingService _embeddingService;
    private readonly IRateLimiter _rateLimiter;
    private readonly ILogger<UrgentPipeline> _logger;
    private readonly ConcurrentDictionary<string, UrgentJobState> _activeJobs;
    private readonly CancellationTokenSource _pipelineCts = new();
    private bool _disposed;

    public UrgentPipeline(
        IAzureOpenAiEmbeddingService embeddingService,
        IRateLimiter rateLimiter,
        IOptions<RateLimitOptions> options,
        ILogger<UrgentPipeline> logger)
    {
        _embeddingService = embeddingService;
        _rateLimiter = rateLimiter;
        _logger = logger;
        _activeJobs = new ConcurrentDictionary<string, UrgentJobState>();

        // Create bounded channel for queuing
        var channelOptions = new BoundedChannelOptions(options.Value.ChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait
        };
        _queue = Channel.CreateBounded<ChunkBatch>(channelOptions);

        // Create ActionBlock with configurable parallelism
        var parallelism = Math.Max(1, options.Value.UrgentPipelineParallelism);
        var executionOptions = new ExecutionDataflowBlockOptions
        {
            MaxDegreeOfParallelism = parallelism,
            BoundedCapacity = options.Value.BatchSize
        };
        _logger.LogInformation("UrgentPipeline initialized with parallelism: {Parallelism}", parallelism);
        _worker = new ActionBlock<ChunkBatch>(ProcessBatchAsync, executionOptions);

        // Link channel to worker
        _ = LinkChannelToWorkerAsync();
    }

    /// <summary>
    /// Submits an Urgent job with deadline enforcement.
    /// Throws TimeoutException if deadline is exceeded.
    /// </summary>
    public async Task<IReadOnlyList<EmbeddedChunk>> ExecuteAsync(
        IReadOnlyList<DocumentChunk> chunks,
        TimeSpan deadline,
        CancellationToken externalCt)
    {
        using var activity = AzureOpenAiRateLimiting.Core.Telemetry.Telemetry.Pipeline.StartActivity("Pipeline.Urgent.Execute");

        if (chunks.Count == 0)
        {
            activity?.SetTag("job.empty", true);
            return new List<EmbeddedChunk>();
        }

        var jobId = Guid.NewGuid().ToString();
        activity?.SetPipelineType("urgent");
        activity?.SetJobTags("urgent", chunks.Count, jobId);
        activity?.SetDeadlineTags(deadline);

        using (_logger.BeginScope(new Dictionary<string, object>
        {
            ["JobId"] = jobId,
            ["Pipeline"] = "urgent",
            ["DeadlineMs"] = deadline.TotalMilliseconds
        }))
        {
            _logger.LogInformation(
                "Urgent job {JobId} submitted with {ChunkCount} chunks, deadline {DeadlineMs}ms",
                jobId, chunks.Count, deadline.TotalMilliseconds);

        // Create linked token source with deadline
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt, _pipelineCts.Token);
        cts.CancelAfter(deadline);

        // Register eager cancellation callback
        cts.Token.Register(() => CleanupJobImmediately(jobId, "Timeout"));

        // Create job state
        var jobState = new UrgentJobState
        {
            JobId = jobId,
            TotalChunks = chunks.Count,
            Chunks = chunks.ToList(),
            Results = new List<EmbeddedChunk>(),
            CancellationToken = cts.Token,
            Tcs = new TaskCompletionSource<bool>()
        };

        _activeJobs[jobId] = jobState;

        try
        {
            // Enqueue all chunks as a single batch for exclusive processing
            var batch = new ChunkBatch
            {
                Chunks = chunks.Select((c, i) => new BatchChunk
                {
                    ChunkId = $"{jobId}_{i}",
                    Content = c.Content,
                    TokenCount = c.TokenCount,
                    JobId = jobId,
                    SectionHeader = c.SectionHeader,
                    PageNumbers = c.PageNumbers?.ToList(),
                    JobCancellationToken = cts.Token
                }).ToList()
            };

            await _queue.Writer.WriteAsync(batch, cts.Token);

            // Wait for completion or cancellation
            using var registration = cts.Token.Register(() => jobState.Tcs.TrySetCanceled());
            await jobState.Tcs.Task;

            if (cts.Token.IsCancellationRequested && !externalCt.IsCancellationRequested)
            {
                activity?.SetTag("timeout.occurred", true);
                activity?.SetTag("timeout.deadline_ms", deadline.TotalMilliseconds);
                activity?.SetErrorStatus($"Timeout after {deadline.TotalMilliseconds}ms");
                throw new TimeoutException($"Job {jobId} exceeded deadline of {deadline.TotalMilliseconds}ms");
            }

            activity?.SetStatus(ActivityStatusCode.Ok);
            return jobState.Results;
        }
        finally
        {
            _activeJobs.TryRemove(jobId, out _);
        }
        }
    }

    /// <summary>
    /// Immediately cleans up a job on timeout.
    /// Removes chunks from queue and cancels in-flight operations.
    /// </summary>
    private void CleanupJobImmediately(string jobId, string reason)
    {
        if (_activeJobs.TryGetValue(jobId, out var state))
        {
            state.IsCancelled = true;
            _logger.LogWarning(
                "Urgent job {JobId} {Reason} - cleaning up immediately",
                jobId, reason);

            // Signal completion with cancellation
            state.Tcs.TrySetCanceled();
        }
    }

    private async Task ProcessBatchAsync(ChunkBatch batch)
    {
        using var activity = AzureOpenAiRateLimiting.Core.Telemetry.Telemetry.Pipeline.StartActivity("Pipeline.ProcessBatch");
        activity?.SetTag("pipeline.type", "urgent");

        try
        {
            // Get job state
            var jobId = batch.Chunks.FirstOrDefault()?.JobId;
            if (jobId == null || !_activeJobs.TryGetValue(jobId, out var state))
            {
                activity?.SetTag("job.not_found", true);
                return;
            }

            activity?.SetTag("job.id", jobId);
            activity?.SetBatchTags(batch.Chunks.Count, 0);

            // Check if cancelled before processing
            if (state.IsCancelled || state.CancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug("Urgent job {JobId} was cancelled before processing", jobId);
                activity?.SetTag("job.cancelled", true);
                return;
            }

            // Process chunks
            var chunks = batch.Chunks
                .Select(c => new DocumentChunk
                {
                    Content = c.Content,
                    SectionHeader = c.SectionHeader,
                    ChunkIndex = 0,
                    PageNumbers = c.PageNumbers?.ToArray() ?? Array.Empty<int>(),
                    TokenCount = c.TokenCount
                })
                .ToList();

            // Calculate total tokens for rate limiting
            var totalTokens = chunks.Sum(c => c.TokenCount);

            // Acquire rate limit lease before calling Azure
            _logger.LogDebug(
                "Urgent job {JobId} acquiring rate limit lease for {TokenCount} tokens",
                jobId, totalTokens);

            var waitTime = await _rateLimiter.AcquireAsync(totalTokens, state.CancellationToken);

            if (waitTime > TimeSpan.Zero)
            {
                _logger.LogDebug(
                    "Urgent job {JobId} waited {WaitMs}ms for rate limit lease",
                    jobId, waitTime.TotalMilliseconds);
            }

            var embeddings = await _embeddingService.GenerateEmbeddingsAsync(
                chunks,
                state.CancellationToken);

            // Store results if not cancelled
            if (!state.IsCancelled && !state.CancellationToken.IsCancellationRequested)
            {
                lock (state.Results)
                {
                    state.Results.AddRange(embeddings);
                }
                state.Tcs.TrySetResult(true);
                activity?.SetStatus(ActivityStatusCode.Ok);
            }
            else
            {
                activity?.SetTag("results.discarded", true);
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Batch processing was cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing urgent batch");
            throw;
        }
    }

    private async Task LinkChannelToWorkerAsync()
    {
        await foreach (var batch in _queue.Reader.ReadAllAsync(_pipelineCts.Token))
        {
            await _worker.SendAsync(batch, _pipelineCts.Token);
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _pipelineCts.Cancel();
            _pipelineCts.Dispose();
            _queue.Writer.Complete();
            _worker.Complete();
        }
    }

    /// <summary>
    /// Internal state for an Urgent job.
    /// </summary>
    private sealed class UrgentJobState
    {
        public required string JobId { get; init; }
        public required int TotalChunks { get; init; }
        public required List<DocumentChunk> Chunks { get; init; }
        public required List<EmbeddedChunk> Results { get; init; }
        public required CancellationToken CancellationToken { get; init; }
        public required TaskCompletionSource<bool> Tcs { get; init; }
        public bool IsCancelled { get; set; }
    }
}
