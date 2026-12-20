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
/// Pipeline for Standard (Normal priority) jobs with shared capacity and preemption support.
/// Jobs can be preempted when Urgent jobs arrive.
/// Uses in-memory processing with cooperative cancellation.
/// </summary>
public sealed class StandardPipeline : IDisposable
{
    private readonly Channel<ChunkBatch> _queue;
    private readonly ActionBlock<ChunkBatch> _worker;
    private readonly IAzureOpenAiEmbeddingService _embeddingService;
    private readonly PreemptionManager _preemptionManager;
    private readonly IRateLimiter _rateLimiter;
    private readonly ILogger<StandardPipeline> _logger;
    private readonly ConcurrentDictionary<string, StandardJobState> _activeJobs;
    private readonly CancellationTokenSource _pipelineCts = new();
    private readonly int _maxParallelism;
    private readonly int _batchSize;
    private bool _disposed;

    public StandardPipeline(
        IAzureOpenAiEmbeddingService embeddingService,
        PreemptionManager preemptionManager,
        IRateLimiter rateLimiter,
        IOptions<RateLimitOptions> options,
        ILogger<StandardPipeline> logger)
    {
        _embeddingService = embeddingService;
        _preemptionManager = preemptionManager;
        _rateLimiter = rateLimiter;
        _logger = logger;
        _activeJobs = new ConcurrentDictionary<string, StandardJobState>();
        _maxParallelism = options.Value.MaxConcurrency;
        _batchSize = options.Value.BatchSize;

        // Create bounded channel for queuing
        var channelOptions = new BoundedChannelOptions(options.Value.ChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait
        };
        _queue = Channel.CreateBounded<ChunkBatch>(channelOptions);

        // Create ActionBlock with configurable parallelism (default from MaxConcurrency)
        var executionOptions = new ExecutionDataflowBlockOptions
        {
            MaxDegreeOfParallelism = _maxParallelism,
            BoundedCapacity = options.Value.BatchSize
        };
        _worker = new ActionBlock<ChunkBatch>(ProcessBatchAsync, executionOptions);

        // Link channel to worker
        _ = LinkChannelToWorkerAsync();
    }

    /// <summary>
    /// Submits a Standard job with deadline and preemption support.
    /// Throws TimeoutException if deadline exceeded, PreemptionException if preempted.
    /// </summary>
    public async Task<IReadOnlyList<EmbeddedChunk>> ExecuteAsync(
        IReadOnlyList<DocumentChunk> chunks,
        TimeSpan deadline,
        CancellationToken preemptionToken,
        CancellationToken externalCt)
    {
        using var activity = AzureOpenAiRateLimiting.Core.Telemetry.Telemetry.Pipeline.StartActivity("Pipeline.Standard.Execute");

        if (chunks.Count == 0)
        {
            activity?.SetTag("job.empty", true);
            return new List<EmbeddedChunk>();
        }

        var jobId = Guid.NewGuid().ToString();
        activity?.SetPipelineType("standard");
        activity?.SetJobTags("standard", chunks.Count, jobId);
        activity?.SetDeadlineTags(deadline);

        // Check preemption immediately
        if (preemptionToken.IsCancellationRequested)
        {
            _logger.LogWarning("Standard job preempted before starting");
            activity?.AddPreemptionEvent("job.preempted.before_start", _preemptionManager.ActiveUrgentJobCount);
            activity?.SetErrorStatus("Preempted before starting");
            throw new PreemptionException("Job was preempted before starting");
        }

        using (_logger.BeginScope(new Dictionary<string, object>
        {
            ["JobId"] = jobId,
            ["Pipeline"] = "standard",
            ["DeadlineMs"] = deadline.TotalMilliseconds
        }))
        {
            _logger.LogInformation(
                "Standard job {JobId} submitted with {ChunkCount} chunks, deadline {DeadlineMs}ms",
                jobId, chunks.Count, deadline.TotalMilliseconds);

        // Create linked token source with deadline, preemption, and external token
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(
            externalCt, preemptionToken, _pipelineCts.Token);
        cts.CancelAfter(deadline);

        // Create job state
        var jobState = new StandardJobState
        {
            JobId = jobId,
            TotalChunks = chunks.Count,
            Chunks = chunks.ToList(),
            Results = new List<EmbeddedChunk>(),
            CancellationToken = cts.Token,
            PreemptionToken = preemptionToken,
            Tcs = new TaskCompletionSource<bool>()
        };

        _activeJobs[jobId] = jobState;

        try
        {
            // Enqueue chunks in batches using configured batch size
            var batchSize = _batchSize;
            for (int i = 0; i < chunks.Count; i += batchSize)
            {
                // Check preemption before enqueuing next batch
                if (preemptionToken.IsCancellationRequested)
                {
                    _logger.LogWarning("Standard job {JobId} preempted during enqueue", jobId);
                    throw new PreemptionException("Job was preempted");
                }

                var batchChunks = chunks.Skip(i).Take(batchSize).ToList();
                var batch = new ChunkBatch
                {
                    Chunks = batchChunks.Select((c, idx) => new BatchChunk
                    {
                        ChunkId = $"{jobId}_{i + idx}",
                        Content = c.Content,
                        TokenCount = c.TokenCount,
                        JobId = jobId,
                        SectionHeader = c.SectionHeader,
                        PageNumbers = c.PageNumbers?.ToList(),
                        JobCancellationToken = cts.Token
                    }).ToList()
                };

                await _queue.Writer.WriteAsync(batch, cts.Token);
            }

            // Wait for completion, timeout, or cancellation
            using var registration = cts.Token.Register(() => jobState.Tcs.TrySetCanceled());
            await jobState.Tcs.Task;

            if (preemptionToken.IsCancellationRequested)
            {
                throw new PreemptionException("Job was preempted");
            }

            if (cts.Token.IsCancellationRequested && !externalCt.IsCancellationRequested)
            {
                throw new TimeoutException($"Job {jobId} exceeded deadline of {deadline.TotalMilliseconds}ms");
            }

            return jobState.Results;
        }
        finally
        {
            _activeJobs.TryRemove(jobId, out _);
        }
        }
    }

    private async Task ProcessBatchAsync(ChunkBatch batch)
    {
        var batchIndex = batch.Chunks.FirstOrDefault()?.ChunkId?.Split('_').LastOrDefault();
        using var activity = AzureOpenAiRateLimiting.Core.Telemetry.Telemetry.Pipeline.StartActivity("Pipeline.ProcessBatch");
        activity?.SetTag("pipeline.type", "standard");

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
            activity?.SetBatchTags(batch.Chunks.Count, int.TryParse(batchIndex, out var idx) ? idx / _batchSize : 0);

            // Check preemption token at batch boundary
            if (state.PreemptionToken.IsCancellationRequested)
            {
                _logger.LogDebug("Standard job {JobId} preempted at batch boundary", jobId);
                activity?.AddPreemptionEvent("job.preempted.at_batch_boundary", _preemptionManager.ActiveUrgentJobCount);
                state.Tcs.TrySetException(new PreemptionException("Job was preempted"));
                return;
            }

            // Check if cancelled before processing
            if (state.CancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug("Standard job {JobId} was cancelled before processing", jobId);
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
                "Standard job {JobId} acquiring rate limit lease for {TokenCount} tokens",
                jobId, totalTokens);

            var waitTime = await _rateLimiter.AcquireAsync(totalTokens, state.CancellationToken);
            activity?.SetTag("rate_limit.wait_ms", waitTime.TotalMilliseconds);

            if (waitTime > TimeSpan.Zero)
            {
                _logger.LogDebug(
                    "Standard job {JobId} waited {WaitMs}ms for rate limit lease",
                    jobId, waitTime.TotalMilliseconds);
            }

            var embeddings = await _embeddingService.GenerateEmbeddingsAsync(
                chunks,
                state.CancellationToken);

            activity?.SetStatus(ActivityStatusCode.Ok);

            // Store results if not cancelled
            if (!state.CancellationToken.IsCancellationRequested)
            {
                lock (state.Results)
                {
                    state.Results.AddRange(embeddings);
                }

                // Check if all batches complete
                if (state.Results.Count >= state.TotalChunks)
                {
                    state.Tcs.TrySetResult(true);
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Standard batch processing was cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing standard batch");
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
    /// Internal state for a Standard job.
    /// </summary>
    private sealed class StandardJobState
    {
        public required string JobId { get; init; }
        public required int TotalChunks { get; init; }
        public required List<DocumentChunk> Chunks { get; init; }
        public required List<EmbeddedChunk> Results { get; init; }
        public required CancellationToken CancellationToken { get; init; }
        public required CancellationToken PreemptionToken { get; init; }
        public required TaskCompletionSource<bool> Tcs { get; init; }
    }
}
