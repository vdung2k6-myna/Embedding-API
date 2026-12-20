using System.Net.Http.Json;
using System.Text.Json.Serialization;
using AzureOpenAiRateLimiting.Core.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AzureOpenAiRateLimiting.Core.Services;

/// <summary>
/// Ollama local embedding provider implementation.
/// Uses OpenAI-compatible API for embedding generation.
/// </summary>
public class OllamaEmbeddingProvider : IEmbeddingProvider
{
    private readonly HttpClient _httpClient;
    private readonly OllamaOptions _options;
    private readonly ILogger<OllamaEmbeddingProvider> _logger;
    private readonly SemaphoreSlim _semaphore;

    public OllamaEmbeddingProvider(
        HttpClient httpClient,
        IOptions<EmbeddingProviderOptions> options,
        ILogger<OllamaEmbeddingProvider> logger)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options.Value.Ollama ?? new OllamaOptions();
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        // Ensure BaseAddress is set (fallback if HttpClient factory didn't configure it)
        if (_httpClient.BaseAddress == null)
        {
            _httpClient.BaseAddress = new Uri(_options.Endpoint);
        }

        var limit = _options.MaxConcurrentRequests <= 0 ? 10 : _options.MaxConcurrentRequests;
        _semaphore = new SemaphoreSlim(limit, limit);
    }

    /// <inheritdoc />
    public string Name => "ollama";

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

        _logger.LogDebug(
            "Waiting to acquire semaphore for Ollama request ({CurrentCount}/{MaxCount} available)",
            _semaphore.CurrentCount, _options.MaxConcurrentRequests);

        await _semaphore.WaitAsync(cancellationToken);
        try
        {
            _logger.LogDebug(
                "Acquired semaphore. Generating {Count} embeddings using Ollama model {Model}",
                texts.Count, _options.Model);

            var request = new OllamaEmbeddingRequest
            {
                Model = _options.Model,
                Input = texts.ToList()
            };

            _logger.LogDebug(
                "Sending request to Ollama: model={Model}, texts={Count}",
                request.Model, request.Input.Count);

            var response = await _httpClient.PostAsJsonAsync(
                "/v1/embeddings",
                request,
                cancellationToken);

            response.EnsureSuccessStatusCode();

            var result = await response.Content
                .ReadFromJsonAsync<OllamaEmbeddingResponse>(cancellationToken);

            if (result?.Data == null || result.Data.Count == 0)
            {
                throw new InvalidOperationException(
                    "Ollama returned empty or null embedding response");
            }

            // Validate that Ollama used the requested model
            if (!string.Equals(result.Model, _options.Model, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogError(
                    "Model mismatch: Requested {RequestedModel} but Ollama used {ActualModel}. " +
                    "Ensure the correct model is loaded with: ollama pull {RequestedModel}",
                    _options.Model, result.Model);
                throw new InvalidOperationException(
                    $"Model mismatch: Requested '{_options.Model}' but Ollama used '{result.Model}'. " +
                    $"Please run: ollama pull {_options.Model}");
            }

            // Sort by index to maintain order
            var embeddings = result.Data
                .OrderBy(e => e.Index)
                .Select(e => new ReadOnlyMemory<float>(e.Embedding.ToArray()))
                .ToList();

            _logger.LogDebug(
                "Successfully generated {Count} embeddings with {Dimensions} dimensions using model {Model}",
                embeddings.Count, embeddings.FirstOrDefault().Length, result.Model);

            return embeddings;
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex,
                "Failed to connect to Ollama at {Endpoint}. " +
                "Ensure Ollama is running with: ollama pull {Model}",
                _httpClient.BaseAddress, _options.Model);
            throw new InvalidOperationException(
                $"Ollama server is not available at {_httpClient.BaseAddress}. " +
                $"Ensure Ollama is running and the '{_options.Model}' model is pulled.",
                ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error calling Ollama");
            throw;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    // OpenAI-compatible request/response models
    private class OllamaEmbeddingRequest
    {
        [JsonPropertyName("model")]
        public string Model { get; set; } = string.Empty;

        [JsonPropertyName("input")]
        public List<string> Input { get; set; } = [];
    }

    private class OllamaEmbeddingResponse
    {
        [JsonPropertyName("data")]
        public List<EmbeddingData> Data { get; set; } = [];

        [JsonPropertyName("model")]
        public string Model { get; set; } = string.Empty;
    }

    private class EmbeddingData
    {
        [JsonPropertyName("embedding")]
        public List<float> Embedding { get; set; } = [];

        [JsonPropertyName("index")]
        public int Index { get; set; }
    }
}
