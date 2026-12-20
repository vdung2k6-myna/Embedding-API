namespace AzureOpenAiRateLimiting.Core.Configuration;

/// <summary>
/// Configuration options for embedding provider selection.
/// </summary>
public class EmbeddingProviderOptions
{
    /// <summary>
    /// Provider to use for embedding generation.
    /// Valid values: "azure", "ollama"
    /// </summary>
    public string Provider { get; set; } = "azure";

    /// <summary>
    /// Azure OpenAI configuration (used when Provider is "azure").
    /// </summary>
    public AzureEmbeddingOptions? Azure { get; set; }

    /// <summary>
    /// Ollama configuration (used when Provider is "ollama").
    /// </summary>
    public OllamaOptions? Ollama { get; set; }
}

/// <summary>
/// Azure OpenAI-specific configuration options.
/// </summary>
public class AzureEmbeddingOptions
{
    /// <summary>
    /// Azure OpenAI endpoint URL.
    /// </summary>
    public string? Endpoint { get; set; }

    /// <summary>
    /// Deployment name for the embedding model.
    /// </summary>
    public string? DeploymentName { get; set; }

    /// <summary>
    /// API key for Azure OpenAI.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Output dimensions (3072 for text-embedding-3-large, 1536 for text-embedding-ada-002).
    /// Default: 3072
    /// </summary>
    public int OutputDimensions { get; set; } = 3072;
}

/// <summary>
/// Ollama-specific configuration options.
/// </summary>
public class OllamaOptions
{
    /// <summary>
    /// Ollama server endpoint URL.
    /// Default: http://localhost:11434
    /// </summary>
    public string Endpoint { get; set; } = "http://localhost:11434";

    /// <summary>
    /// Model name to use for embeddings.
    /// Examples: "mxbai-embed-large", "nomic-embed-text"
    /// Default: mxbai-embed-large
    /// </summary>
    public string Model { get; set; } = "mxbai-embed-large";

    /// <summary>
    /// Output dimensions (1024 for mxbai-embed-large, 768 for nomic-embed-text).
    /// Default: 1024
    /// </summary>
    public int OutputDimensions { get; set; } = 1024;

    /// <summary>
    /// Request timeout in seconds.
    /// Default: 60
    /// </summary>
    public int TimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum concurrent requests to Ollama server.
    /// Prevents overwhelming Ollama under high load.
    /// Default: 10
    /// </summary>
    public int MaxConcurrentRequests { get; set; } = 10;
}
