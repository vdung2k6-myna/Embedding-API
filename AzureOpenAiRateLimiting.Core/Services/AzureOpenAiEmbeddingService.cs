using Azure;
using Azure.AI.OpenAI;
using AzureOpenAiRateLimiting.Core.Configuration;
using AzureOpenAiRateLimiting.Core.Models;
using AzureOpenAiRateLimiting.Core.RateLimiting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI.Embeddings;
using Polly;
using Polly.Retry;

namespace AzureOpenAiRateLimiting.Core.Services;

/// <summary>
/// Azure OpenAI embedding service with batch processing and retry logic for rate limiting.
/// Supports both predictive and reactive rate limiting modes.
/// </summary>
public sealed class AzureOpenAiEmbeddingService : IAzureOpenAiEmbeddingService
{
    private readonly AzureOpenAIClient _client;
    private readonly EmbeddingProviderOptions _providerOptions;
    private readonly RateLimitOptions _rateLimitOptions;
    private readonly AzureRateLimitTracker? _rateLimitTracker;
    private readonly ILogger<AzureOpenAiEmbeddingService> _logger;
    private readonly AsyncRetryPolicy _retryPolicy;

    public AzureOpenAiEmbeddingService(
        AzureOpenAIClient client,
        IOptions<EmbeddingProviderOptions> providerOptions,
        IOptions<RateLimitOptions> rateLimitOptions,
        ILogger<AzureOpenAiEmbeddingService> logger,
        AzureRateLimitTracker? rateLimitTracker = null)
    {
        _client = client;
        _providerOptions = providerOptions.Value;
        _rateLimitOptions = rateLimitOptions.Value;
        _logger = logger;
        _rateLimitTracker = rateLimitTracker;

        // Configure retry policy for 429 responses
        _retryPolicy = Policy
            .Handle<Azure.RequestFailedException>(ex => ex.Status == 429)
            .WaitAndRetryAsync(
                retryCount: 3,
                sleepDurationProvider: retryAttempt =>
                    TimeSpan.FromSeconds(Math.Pow(2, retryAttempt)),
                onRetry: (exception, timeSpan, retryCount, context) =>
                {
                logger.LogWarning(
                    "Rate limit hit (429). Retry {RetryCount}/3 in {Delay}s.",
                    retryCount,
                    timeSpan.TotalSeconds);
                });
    }

    public async Task<IReadOnlyList<EmbeddedChunk>> GenerateEmbeddingsAsync(
        IReadOnlyList<DocumentChunk> chunks,
        CancellationToken cancellationToken = default)
    {
        if (chunks.Count == 0)
        {
            return [];
        }

        var batchSize = _rateLimitOptions.BatchSize;
        var totalChunks = chunks.Count;
        var batchCount = (int)Math.Ceiling((double)totalChunks / batchSize);

        _logger.LogInformation(
            "Generating embeddings for {TotalChunks} chunks in {BatchCount} batches (batch size: {BatchSize})",
            totalChunks, batchCount, batchSize);

        var embeddedChunks = new List<EmbeddedChunk>();
        var embeddingClient = _client.GetEmbeddingClient(_providerOptions.Azure?.DeploymentName ?? "text-embedding-3-large");

        for (int batchIndex = 0; batchIndex < batchCount; batchIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var batchStart = batchIndex * batchSize;
            var batchEnd = Math.Min(batchStart + batchSize, totalChunks);
            var batchChunks = chunks.Skip(batchStart).Take(batchEnd - batchStart).ToList();
            var batchTexts = batchChunks.Select(c => c.Content).ToArray();

            _logger.LogDebug(
                "Processing batch {CurrentBatch}/{TotalBatches} ({Count} chunks)",
                batchIndex + 1, batchCount, batchChunks.Count);

            // Execute with retry policy
            var response = await _retryPolicy.ExecuteAsync(async ct =>
            {
                return await embeddingClient.GenerateEmbeddingsAsync(
                    batchTexts,
                    cancellationToken: ct);
            }, cancellationToken);

            // Extract rate limit headers from Azure response (for Reactive mode)
            ExtractAndUpdateRateLimits(response);

            var embeddings = response.Value
                .OrderBy(e => e.Index)
                .Select(e => e.ToFloats())
                .ToList();

            // Combine chunks with embeddings
            for (int i = 0; i < batchChunks.Count; i++)
            {
                var chunk = batchChunks[i];
                embeddedChunks.Add(new EmbeddedChunk
                {
                    Content = chunk.Content,
                    SectionHeader = chunk.SectionHeader,
                    ChunkIndex = chunk.ChunkIndex,
                    PageNumbers = chunk.PageNumbers,
                    TokenCount = chunk.TokenCount,
                    Embedding = embeddings[i]
                });
            }

            _logger.LogDebug(
                "Completed batch {CurrentBatch}/{TotalBatches} - Total embeddings: {Total}",
                batchIndex + 1, batchCount, embeddedChunks.Count);
        }

        _logger.LogInformation(
            "Successfully generated {Count} embeddings ({Dimensions} dimensions each)",
            embeddedChunks.Count,
            embeddedChunks.FirstOrDefault()?.Embedding.Length ?? 0);

        return embeddedChunks;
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
            return await GenerateEmbeddingsAsync(chunks, cts.Token);
        }
        catch (OperationCanceledException) when (cts.Token.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // Deadline exceeded (not external cancellation)
            throw new TimeoutException($"Embedding generation exceeded deadline of {deadline.TotalSeconds}s");
        }
    }

    /// <summary>
    /// Extracts rate limit headers from Azure response and updates the tracker.
    /// Only applies when using Reactive rate limiting mode.
    /// </summary>
    private void ExtractAndUpdateRateLimits(dynamic result)
    {
        // Only update if we have a rate limit tracker (Reactive mode)
        if (_rateLimitTracker == null)
            return;

        try
        {
            // Access raw HTTP response to get headers
            var rawResponse = result.GetRawResponse();
            if (rawResponse == null)
                return;

            var headers = rawResponse.Headers;

            // Try to get rate limit headers
            int? remainingTokens = null;
            int? remainingRequests = null;

            string tokensValue = string.Empty;
            int tokens = 0;
            if (headers.TryGetValue("x-ratelimit-remaining-tokens", out tokensValue) &&
                int.TryParse(tokensValue, out tokens))
            {
                remainingTokens = tokens;
            }

            string requestsValue = string.Empty;
            int requests = 0;
            if (headers.TryGetValue("x-ratelimit-remaining-requests", out requestsValue) &&
                int.TryParse(requestsValue, out requests))
            {
                remainingRequests = requests;
            }

            // Update rate limiter with actual values from Azure
            if (remainingTokens.HasValue || remainingRequests.HasValue)
            {
                _rateLimitTracker.UpdateFromHeaders(remainingTokens, remainingRequests);

                _logger.LogDebug(
                    "Azure rate limits - Remaining TPM: {Tpm}, RPM: {Rpm}",
                    remainingTokens?.ToString() ?? "N/A",
                    remainingRequests?.ToString() ?? "N/A");
            }
        }
        catch (Exception ex)
        {
            // Don't fail the request if header extraction fails
            _logger.LogDebug(ex, "Failed to extract rate limit headers from Azure response");
        }
    }
}
