namespace AzureOpenAiRateLimiting.Core.Services;

/// <summary>
/// Abstraction for embedding generation providers.
/// Supports multiple backends (Azure OpenAI, Ollama) with unified interface.
/// </summary>
public interface IEmbeddingProvider
{
    /// <summary>
    /// Provider name identifier (e.g., "azure", "ollama").
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Output dimension of embeddings (e.g., 3072 for Azure, 1024 for Ollama MXBAI).
    /// </summary>
    int OutputDimensions { get; }

    /// <summary>
    /// Generates embeddings for the provided texts.
    /// </summary>
    /// <param name="texts">Texts to embed</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Embedding vectors in same order as input</returns>
    Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(
        IReadOnlyList<string> texts,
        CancellationToken cancellationToken = default);
}
