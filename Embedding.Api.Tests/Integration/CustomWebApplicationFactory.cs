using System.Collections.Concurrent;
using AzureOpenAiRateLimiting.Core.Configuration;
using AzureOpenAiRateLimiting.Core.Models;
using AzureOpenAiRateLimiting.Core.Orchestrator;
using AzureOpenAiRateLimiting.Core.RateLimiting;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;


namespace Embedding.Api.Tests.Integration;

/// <summary>
/// Custom WebApplicationFactory for integration testing.
/// Uses mock embedding service to avoid Azure OpenAI dependencies.
/// Ensures test isolation by replacing stateful singletons.
/// </summary>
public class CustomWebApplicationFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((context, config) =>
        {
            // Add test configuration with mock service enabled
            config.AddInMemoryCollection(new Dictionary<string, string>
            {
                ["AzureOpenAI:Endpoint"] = "https://test.openai.azure.com",
                ["AzureOpenAI:ApiKey"] = "test-key",
                ["AzureOpenAI:EmbeddingDeploymentName"] = "test-embedding-model",
                ["RateLimiting:TokensPerMinute"] = "10000",
                ["RateLimiting:RequestsPerMinute"] = "600",
                ["RateLimiting:BatchSize"] = "1",
                ["RateLimiting:MaxTokensPerChunk"] = "8000",
                ["RateLimiting:CircuitBreakerThreshold"] = "10",
                ["RateLimiting:CircuitBreakerCooldownSeconds"] = "1",
                ["RateLimiting:MaxRetryAttempts"] = "1",
                ["RateLimiting:MaxConcurrency"] = "1",
                ["RateLimiting:MinWorkers"] = "1",
                ["RateLimiting:MaxWorkers"] = "2",
                ["RateLimiting:ChannelCapacity"] = "100",
                ["RateLimiting:ScaleUpThreshold"] = "10",
                ["RateLimiting:IdleWorkerTimeout"] = "00:00:05",
                ["RateLimiting:ScalingInterval"] = "00:00:01",
                ["RateLimiting:RequestWindowSeconds"] = "1",
                // Enable mock service for testing
                ["RateLimiting:UseMockEmbeddingService"] = "true"
            }!);
        });

        // Replace stateful singletons to ensure test isolation
        builder.ConfigureServices(services =>
        {
            // Remove and replace stateful services
            RemoveAndReplaceStatefulServices(services);
        });
    }

    private static void RemoveAndReplaceStatefulServices(IServiceCollection services)
    {
        // Replace EmbeddingRateLimiter (stateful)
        var rateLimiterDescriptor = services.FirstOrDefault(
            d => d.ServiceType == typeof(EmbeddingRateLimiter));
        if (rateLimiterDescriptor != null)
        {
            services.Remove(rateLimiterDescriptor);
        }

        services.AddSingleton<EmbeddingRateLimiter>(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<RateLimitOptions>>().Value;
            return new EmbeddingRateLimiter(
                tokensPerMinute: options.TokensPerMinute,
                requestsPerMinute: options.RequestsPerMinute);
        });

        // Replace IAsyncPolicy (circuit breaker) (stateful)
        var circuitBreakerDescriptor = services.FirstOrDefault(
            d => d.ServiceType == typeof(IAsyncPolicy));
        if (circuitBreakerDescriptor != null)
        {
            services.Remove(circuitBreakerDescriptor);
        }

        services.AddSingleton<IAsyncPolicy>(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<RateLimitOptions>>().Value;
            return Policy
                .Handle<Exception>()
                .CircuitBreakerAsync(
                    exceptionsAllowedBeforeBreaking: options.CircuitBreakerThreshold,
                    durationOfBreak: TimeSpan.FromSeconds(options.CircuitBreakerCooldownSeconds));
        });

        // Test-specific service configuration can be added here
    }
}
