using AzureOpenAiRateLimiting.Core.Configuration;
using AzureOpenAiRateLimiting.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AzureOpenAiRateLimiting.Core.Services;

/// <summary>
/// Adapter that implements IAzureOpenAiEmbeddingService using IEmbeddingProvider.
/// This allows existing pipelines and background jobs to work with any provider (Azure or Ollama).
/// </summary>
public class EmbeddingProviderAdapter : IAzureOpenAiEmbeddingService
{
    private readonly IEmbeddingProvider _provider;
    private readonly ILogger<EmbeddingProviderAdapter> _logger;

    public EmbeddingProviderAdapter(
        IEmbeddingProvider provider,
        ILogger<EmbeddingProviderAdapter> logger)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EmbeddedChunk>> GenerateEmbeddingsAsync(
        IReadOnlyList<DocumentChunk> chunks,
        CancellationToken cancellationToken = default)
    {
        if (chunks.Count == 0)
        {
            return [];
        }

        _logger.LogDebug(
            "Generating embeddings for {Count} chunks using provider {Provider}",
            chunks.Count, _provider.Name);

        // Extract text content from chunks
        var texts = chunks.Select(c => c.Content).ToList();

        // Generate embeddings using the provider
        var embeddings = await _provider.GenerateEmbeddingsAsync(texts, cancellationToken);

        // Map back to EmbeddedChunk format
        var embeddedChunks = new List<EmbeddedChunk>();
        for (int i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i];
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
            "Successfully generated {Count} embeddings with {Dimensions} dimensions using {Provider}",
            embeddedChunks.Count, _provider.OutputDimensions, _provider.Name);

        return embeddedChunks;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EmbeddedChunk>> GenerateEmbeddingsWithDeadlineAsync(
        IReadOnlyList<DocumentChunk> chunks,
        TimeSpan deadline,
        CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(deadline);

        try
        {
            return await GenerateEmbeddingsAsync(chunks, cts.Token);
        }
        catch (OperationCanceledException) when (cts.Token.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Embedding generation exceeded deadline of {deadline.TotalSeconds}s");
        }
    }
}
