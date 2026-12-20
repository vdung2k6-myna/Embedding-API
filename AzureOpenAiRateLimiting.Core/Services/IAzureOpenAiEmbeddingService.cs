using AzureOpenAiRateLimiting.Core.Models;

namespace AzureOpenAiRateLimiting.Core.Services;

/// <summary>
/// Service for generating embeddings using Azure OpenAI.
/// </summary>
public interface IAzureOpenAiEmbeddingService
{
    /// <summary>
    /// Generates embeddings for the provided chunks in batches.
    /// </summary>
    Task<IReadOnlyList<EmbeddedChunk>> GenerateEmbeddingsAsync(
        IReadOnlyList<DocumentChunk> chunks,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Generates embeddings with a deadline. Throws TimeoutException if deadline is exceeded.
    /// Used by Search tier for synchronous requests with SLA requirements.
    /// </summary>
    Task<IReadOnlyList<EmbeddedChunk>> GenerateEmbeddingsWithDeadlineAsync(
        IReadOnlyList<DocumentChunk> chunks,
        TimeSpan deadline,
        CancellationToken cancellationToken = default);
}
