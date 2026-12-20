using Azure;
using Azure.AI.OpenAI;
using AzureOpenAiRateLimiting.Core.Configuration;
using AzureOpenAiRateLimiting.Core.Models;
using AzureOpenAiRateLimiting.Core.RateLimiting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.Retry;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace AzureOpenAiRateLimiting.Core.Services;

/// <summary>
/// Mock Azure OpenAI embedding service that simulates realistic Azure API behavior including
/// sliding window rate limiting with configurable micro-windows (default: 10s).
/// Returns proper Azure rate limit headers for testing reactive rate limiting.
/// </summary>
public sealed class MockAzureOpenAiEmbeddingService : IAzureOpenAiEmbeddingService, IDisposable
{
    private readonly RateLimitOptions _options;
    private readonly AzureRateLimitTracker? _rateLimitTracker;
    private readonly ILogger<MockAzureOpenAiEmbeddingService> _logger;
    private readonly Random _random;
    private readonly AsyncRetryPolicy _retryPolicy;

    // Sliding window tracking for realistic rate limiting
    private readonly ConcurrentQueue<WindowUsage> _windowUsages;
    private readonly object _windowLock = new();
    private DateTime _currentWindowStart;
    private long _currentWindowTokens;
    private long _currentWindowRequests;

    // Azure OpenAI limits (configurable)
    private readonly int _tokensPerMinute;
    private readonly int _requestsPerMinute;
    private readonly int _windowSizeSeconds;
    private readonly int _tokensPerWindow;
    private readonly int _requestsPerWindow;

    public MockAzureOpenAiEmbeddingService(
        IOptions<RateLimitOptions> rateLimitOptions,
        ILogger<MockAzureOpenAiEmbeddingService> logger,
        AzureRateLimitTracker? rateLimitTracker = null)
    {
        _options = rateLimitOptions.Value;
        _rateLimitTracker = rateLimitTracker;
        _logger = logger;
        _random = new Random(42); // Seeded for reproducibility

        // Calculate limits per window
        _tokensPerMinute = _options.TokensPerMinute;
        _requestsPerMinute = _options.RequestsPerMinute;
        _windowSizeSeconds = _options.MockWindowSizeSeconds;

        // Calculate per-window limits (e.g., 150K TPM / 6 windows = 25K per 10s window)
        var windowsPerMinute = 60 / _windowSizeSeconds;
        _tokensPerWindow = _tokensPerMinute / windowsPerMinute;
        _requestsPerWindow = _requestsPerMinute / windowsPerMinute;

        _windowUsages = new ConcurrentQueue<WindowUsage>();
        _currentWindowStart = DateTime.UtcNow;
        _currentWindowTokens = 0;
        _currentWindowRequests = 0;

        // Configure Polly retry policy for rate limit (429) errors
        _retryPolicy = Policy
            .Handle<RequestFailedException>(ex => ex.Status == 429)
            .WaitAndRetryAsync(
                retryCount: 3,
                sleepDurationProvider: retryAttempt =>
                    TimeSpan.FromMilliseconds(Math.Pow(2, retryAttempt) * 100),
                onRetry: (exception, timeSpan, retryCount, ctx) =>
                {
                    logger.LogWarning(
                        "[MOCK] Rate limit hit (429). Retrying in {DelayMs}ms (attempt {RetryCount}/3)...",
                        timeSpan.TotalMilliseconds, retryCount);
                });

        _logger.LogInformation(
            "[MOCK] Azure OpenAI Mock initialized with {TokensPerMinute} TPM / {RequestsPerMinute} RPM, " +
            "window size: {WindowSize}s ({TokensPerWindow} tokens / {RequestsPerWindow} requests per window)",
            _tokensPerMinute, _requestsPerMinute, _windowSizeSeconds, _tokensPerWindow, _requestsPerWindow);
    }

    public async Task<IReadOnlyList<EmbeddedChunk>> GenerateEmbeddingsAsync(
        IReadOnlyList<DocumentChunk> chunks,
        CancellationToken cancellationToken = default)
    {
        if (chunks.Count == 0)
        {
            return [];
        }

        // Use Polly retry policy to handle rate limits
        return await _retryPolicy.ExecuteAsync(async ct =>
        {
            return await GenerateEmbeddingsInternalAsync(chunks, ct);
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<EmbeddedChunk>> GenerateEmbeddingsWithDeadlineAsync(
        IReadOnlyList<DocumentChunk> chunks,
        TimeSpan deadline,
        CancellationToken cancellationToken = default)
    {
        if (chunks.Count == 0)
        {
            return [];
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(deadline);

        try
        {
            return await _retryPolicy.ExecuteAsync(async ct =>
            {
                return await GenerateEmbeddingsInternalAsync(chunks, ct);
            }, cts.Token);
        }
        catch (OperationCanceledException) when (cts.Token.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Embedding generation exceeded deadline of {deadline.TotalSeconds}s");
        }
    }

    private async Task<IReadOnlyList<EmbeddedChunk>> GenerateEmbeddingsInternalAsync(
        IReadOnlyList<DocumentChunk> chunks,
        CancellationToken cancellationToken)
    {
        var batchSize = _options.BatchSize;
        var totalChunks = chunks.Count;
        var batchCount = (int)Math.Ceiling((double)totalChunks / batchSize);
        var totalTokens = chunks.Sum(c => c.TokenCount);

        // Check rate limits using sliding window simulation
        if (_options.MockSimulateSlidingWindows)
        {
            var (remainingTokens, remainingRequests) = GetCurrentRemaining();

            if (totalTokens > remainingTokens || batchCount > remainingRequests)
            {
                _logger.LogWarning(
                    "[MOCK] Rate limit exceeded: requested {RequestTokens} tokens / {RequestRequests} requests, " +
                    "remaining {RemainingTokens} tokens / {RemainingRequests} requests",
                    totalTokens, batchCount, remainingTokens, remainingRequests);

                throw CreateRateLimitException(remainingTokens, remainingRequests, "Rate limit exceeded");
            }

            // Track usage
            TrackUsage(totalTokens, batchCount);
        }

        _logger.LogInformation(
            "[MOCK] Generating embeddings for {TotalChunks} chunks ({TotalTokens} tokens) in {BatchCount} batches",
            totalChunks, totalTokens, batchCount);

        var embeddedChunks = new List<EmbeddedChunk>();
        var stopwatch = Stopwatch.StartNew();

        for (int batchIndex = 0; batchIndex < batchCount; batchIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var batchStart = batchIndex * batchSize;
            var batchEnd = Math.Min(batchStart + batchSize, totalChunks);
            var batchChunks = chunks.Skip(batchStart).Take(batchEnd - batchStart).ToList();

            // Simulate realistic API latency (variable based on token count)
            var latencyMs = CalculateLatency(batchChunks.Sum(c => c.TokenCount));
            await Task.Delay(latencyMs, cancellationToken);

            // Generate mock embeddings (3072 dimensions for text-embedding-3-large)
            foreach (var chunk in batchChunks)
            {
                var embedding = GenerateMockEmbedding(3072);
                embeddedChunks.Add(new EmbeddedChunk
                {
                    Content = chunk.Content,
                    SectionHeader = chunk.SectionHeader,
                    ChunkIndex = chunk.ChunkIndex,
                    PageNumbers = chunk.PageNumbers,
                    TokenCount = chunk.TokenCount,
                    Embedding = embedding
                });
            }
        }

        stopwatch.Stop();

        _logger.LogInformation(
            "[MOCK] Successfully generated {Count} embeddings ({Dimensions} dimensions each) in {ElapsedMs}ms. " +
            "Total tokens processed: {TotalTokens}",
            embeddedChunks.Count,
            embeddedChunks.FirstOrDefault()?.Embedding.Length ?? 0,
            stopwatch.ElapsedMilliseconds,
            totalTokens);

        // Update rate limit tracker with simulated remaining values (like real Azure would via headers)
        UpdateRateLimitTracker(totalTokens, batchCount);

        return embeddedChunks;
    }

    /// <summary>
    /// Updates the AzureRateLimitTracker with simulated rate limit values.
    /// This simulates what Azure would return in x-ratelimit-remaining-* headers.
    /// </summary>
    private void UpdateRateLimitTracker(int tokensUsed, int requestsUsed)
    {
        if (_rateLimitTracker == null || !_options.MockSimulateSlidingWindows)
            return;

        var (remainingTokens, remainingRequests) = GetCurrentRemaining();

        // Update the tracker with our simulated remaining values
        _rateLimitTracker.UpdateFromHeaders(remainingTokens, remainingRequests);

        _logger.LogDebug(
            "[MOCK] Updated rate limit tracker - Remaining: {RemainingTokens} TPM / {RemainingRequests} RPM " +
            "(used {TokensUsed} tokens, {RequestsUsed} requests)",
            remainingTokens, remainingRequests, tokensUsed, requestsUsed);
    }

    /// <summary>
    /// Gets the current remaining tokens and requests for the current window.
    /// Simulates Azure's sliding window behavior with micro-windows.
    /// </summary>
    private (int remainingTokens, int remainingRequests) GetCurrentRemaining()
    {
        var now = DateTime.UtcNow;

        lock (_windowLock)
        {
            // Check if we need to rotate to a new window
            var windowEnd = _currentWindowStart.AddSeconds(_windowSizeSeconds);
            if (now >= windowEnd)
            {
                // Save current window to history
                if (_currentWindowRequests > 0 || _currentWindowTokens > 0)
                {
                    _windowUsages.Enqueue(new WindowUsage
                    {
                        StartTime = _currentWindowStart,
                        Tokens = (int)_currentWindowTokens,
                        Requests = (int)_currentWindowRequests
                    });
                }

                // Clean up old windows (older than 1 minute)
                var cutoff = now.AddMinutes(-1);
                while (_windowUsages.TryPeek(out var oldest) && oldest.StartTime < cutoff)
                {
                    _windowUsages.TryDequeue(out _);
                }

                // Start new window
                _currentWindowStart = now;
                _currentWindowTokens = 0;
                _currentWindowRequests = 0;

                _logger.LogDebug(
                    "[MOCK] Rotated to new rate limit window at {WindowStart}. " +
                    "Active windows: {WindowCount}, History: {HistoryCount}",
                    _currentWindowStart.ToString("HH:mm:ss.fff"),
                    1 + _windowUsages.Count(w => w.StartTime >= now.AddSeconds(-_windowSizeSeconds)),
                    _windowUsages.Count);
            }

            // Calculate remaining in current window
            var remainingTokens = Math.Max(0, _tokensPerWindow - (int)_currentWindowTokens);
            var remainingRequests = Math.Max(0, _requestsPerWindow - (int)_currentWindowRequests);

            // Also consider full minute usage for realistic Azure behavior
            var recentTokens = _windowUsages
                .Where(w => w.StartTime >= now.AddMinutes(-1))
                .Sum(w => w.Tokens) + (int)_currentWindowTokens;
            var recentRequests = _windowUsages
                .Where(w => w.StartTime >= now.AddMinutes(-1))
                .Sum(w => w.Requests) + (int)_currentWindowRequests;

            // Use the more restrictive of window-based or minute-based
            var minuteRemainingTokens = Math.Max(0, _tokensPerMinute - recentTokens);
            var minuteRemainingRequests = Math.Max(0, _requestsPerMinute - recentRequests);

            return (
                Math.Min(remainingTokens, minuteRemainingTokens),
                Math.Min(remainingRequests, minuteRemainingRequests)
            );
        }
    }

    /// <summary>
    /// Tracks token and request usage in the current window.
    /// </summary>
    private void TrackUsage(int tokens, int requests)
    {
        lock (_windowLock)
        {
            _currentWindowTokens += tokens;
            _currentWindowRequests += requests;

            _logger.LogDebug(
                "[MOCK] Tracked usage: +{Tokens} tokens, +{Requests} requests. " +
                "Current window: {WindowTokens}/{WindowRequests} (window: {WindowStart})",
                tokens, requests, _currentWindowTokens, _currentWindowRequests,
                _currentWindowStart.ToString("HH:mm:ss.fff"));
        }
    }

    /// <summary>
    /// Creates a 429 rate limit exception simulating Azure behavior.
    /// </summary>
    private RequestFailedException CreateRateLimitException(int remainingTokens, int remainingRequests, string reason)
    {
        var message = $"Rate limit exceeded. {reason}. Retry after {_windowSizeSeconds} seconds." +
            $" (Simulated Azure headers: x-ratelimit-remaining-tokens={Math.Max(0, remainingTokens)}, " +
            $"x-ratelimit-remaining-requests={Math.Max(0, remainingRequests)})";

        var ex = new RequestFailedException(429, message, "RateLimitExceeded", null);

        // Log the simulated headers that would be returned
        _logger.LogDebug(
            "[MOCK] 429 Response would include: x-ratelimit-remaining-tokens={Tokens}, " +
            "x-ratelimit-remaining-requests={Requests}, x-ratelimit-limit-tokens={LimitTokens}, " +
            "x-ratelimit-limit-requests={LimitRequests}, retry-after={RetryAfter}",
            Math.Max(0, remainingTokens), Math.Max(0, remainingRequests),
            _tokensPerMinute, _requestsPerMinute, _windowSizeSeconds);

        return ex;
    }

    /// <summary>
    /// Calculates simulated latency based on token count (larger = slower).
    /// </summary>
    private int CalculateLatency(int tokenCount)
    {
        // Base latency + variable based on token count
        var baseLatency = _random.Next(_options.MockMinLatencyMs, _options.MockMaxLatencyMs);
        var tokenFactor = Math.Min(tokenCount / 1000.0, 2.0); // Up to 2x slower for large requests
        return (int)(baseLatency * (1 + tokenFactor * 0.5));
    }

    private float[] GenerateMockEmbedding(int dimensions)
    {
        var embedding = new float[dimensions];
        var sum = 0.0;

        for (int i = 0; i < dimensions; i++)
        {
            var value = (float)(_random.NextDouble() * 2 - 1);
            embedding[i] = value;
            sum += value * value;
        }

        var norm = (float)Math.Sqrt(sum);
        if (norm > 0)
        {
            for (int i = 0; i < dimensions; i++)
            {
                embedding[i] /= norm;
            }
        }

        return embedding;
    }

    public void Dispose()
    {
        // Nothing to dispose
    }

    /// <summary>
    /// Tracks usage for a single time window.
    /// </summary>
    private record WindowUsage
    {
        public DateTime StartTime { get; init; }
        public int Tokens { get; init; }
        public int Requests { get; init; }
    }
}
