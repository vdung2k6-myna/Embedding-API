using AzureOpenAiRateLimiting.Core.Extensions;

namespace Embedding.Api.Configuration;

/// <summary>
/// Extension methods for registering Embedding API services.
/// </summary>
public static class EndpointServiceExtensions
{
    /// <summary>
    /// Adds Embedding API services and Core services to the dependency injection container.
    /// </summary>
    public static IServiceCollection AddEmbeddingEndpoints(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Register Core services first (includes AzureOpenAiEmbeddingService, rate limiting, etc.)
        services.AddAzureOpenAiRateLimiting(configuration);

        // Register embedding providers (Azure or Ollama based on configuration)
        // Must be called AFTER AddAzureOpenAiRateLimiting because AzureOpenAiEmbeddingProvider
        // depends on AzureOpenAiEmbeddingService
        services.AddEmbeddingProviders(configuration);

        // Register Hangfire services for background job processing
        // Note: Requires a connection string named "Hangfire" in configuration
        services.AddHangfireServices(configuration);

        return services;
    }
}
