using AzureOpenAiRateLimiting.Core.Configuration;
using AzureOpenAiRateLimiting.Core.Models;
using Microsoft.Extensions.Options;

namespace AzureOpenAiRateLimiting.Core.Services;

/// <summary>
/// Azure OpenAI implementation of IEmbeddingProvider.
/// Wraps existing AzureOpenAiEmbeddingService to provide unified interface.
/// </summary>
public class AzureOpenAiEmbeddingProvider : IEmbeddingProvider
{
    private readonly AzureOpenAiEmbeddingService _azureService;
    private readonly AzureEmbeddingOptions _options;

    public AzureOpenAiEmbeddingProvider(
        AzureOpenAiEmbeddingService azureService,
        IOptions<EmbeddingProviderOptions> options)
    {
        _azureService = azureService ?? throw new ArgumentNullException(nameof(azureService));
        _options = options.Value.Azure ?? new AzureEmbeddingOptions();
    }

    /// <inheritdoc />
    public string Name => "azure";

    /// <inheritdoc />
    public int OutputDimensions => _options.OutputDimensions;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(
        IReadOnlyList<string> texts,
        CancellationToken cancellationToken = default)
    {
        if (texts.Count == 0)
        {
            return [];
        }

        // Convert texts to DocumentChunks
        var chunks = texts.Select((text, index) => new DocumentChunk
        {
            Content = text,
            ChunkIndex = index,
            TokenCount = 0 // Token count not needed for embedding generation
        }).ToList();

        // Delegate to existing Azure service
        var embeddedChunks = await _azureService.GenerateEmbeddingsAsync(chunks, cancellationToken);

        // Extract raw embeddings
        return embeddedChunks.Select(ec => ec.Embedding).ToList();
    }
}
