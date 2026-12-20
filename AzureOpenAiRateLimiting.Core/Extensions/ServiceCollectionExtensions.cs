using System;
using System.ClientModel;
using Azure.AI.OpenAI;
using AzureOpenAiRateLimiting.Core.Configuration;
using AzureOpenAiRateLimiting.Core.Monitoring;
using AzureOpenAiRateLimiting.Core.Orchestrator;
using AzureOpenAiRateLimiting.Core.RateLimiting;
using AzureOpenAiRateLimiting.Core.Services;
using Hangfire;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;

namespace AzureOpenAiRateLimiting.Core.Extensions;

/// <summary>
/// Extension methods for registering Azure OpenAI Rate Limiting services.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Adds Azure OpenAI Rate Limiting Core services to the dependency injection container.
    /// </summary>
    public static IServiceCollection AddAzureOpenAiRateLimiting(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Configuration
        services.Configure<RateLimitOptions>(
            configuration.GetSection(RateLimitOptions.SectionName));

        // Read RateLimitOptions early to check mock mode (use GetSection directly to avoid validation)
        var rateLimitingSection = configuration.GetSection(RateLimitOptions.SectionName);
        var useMockService = rateLimitingSection.GetValue<bool?>("UseMockEmbeddingService") ?? false;

        // Validate configuration
        services.AddSingleton<IValidateOptions<RateLimitOptions>, RateLimitOptionsValidator>();

        // Rate Limiters - Register both implementations

        // 1. Predictive Rate Limiter - Using System.Threading.RateLimiting
        services.AddSingleton<EmbeddingRateLimiter>(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<RateLimitOptions>>().Value;

            return new EmbeddingRateLimiter(
                tokensPerMinute: options.TokensPerMinute,
                requestsPerMinute: options.RequestsPerMinute,
                tokenQueueLimit: options.ChannelCapacity,
                requestQueueLimit: options.ChannelCapacity);
        });

        // 2. Reactive Rate Limiter - Using Azure's actual rate limit headers
        services.AddSingleton<AzureRateLimitTracker>(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<RateLimitOptions>>().Value;
            var logger = serviceProvider.GetService<ILogger<AzureRateLimitTracker>>();

            return new AzureRateLimitTracker(
                defaultTokensPerMinute: options.TokensPerMinute,
                defaultRequestsPerMinute: options.RequestsPerMinute,
                logger: logger);
        });

        // Rate Limiter interface - Returns the appropriate implementation based on configuration
        services.AddSingleton<IRateLimiter>(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<RateLimitOptions>>().Value;

            return options.RateLimiterMode switch
            {
                RateLimiterMode.Reactive => serviceProvider.GetRequiredService<AzureRateLimitTracker>(),
                RateLimiterMode.Predictive or _ => serviceProvider.GetRequiredService<EmbeddingRateLimiter>()
            };
        });

        // Circuit Breaker - Using Polly
        services.AddSingleton<IAsyncPolicy>(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<RateLimitOptions>>().Value;
            return Policy
                .Handle<HttpRequestException>()
                .Or<Exception>()
                .CircuitBreakerAsync(
                    exceptionsAllowedBeforeBreaking: options.CircuitBreakerThreshold,
                    durationOfBreak: TimeSpan.FromSeconds(options.CircuitBreakerCooldownSeconds));
        });

        // Azure OpenAI Client - only registered when not using mock service
        if (!useMockService)
        {
            services.AddSingleton<AzureOpenAIClient>(serviceProvider =>
            {
                var providerOptions = serviceProvider.GetRequiredService<IOptions<EmbeddingProviderOptions>>().Value;
                return new AzureOpenAIClient(
                    new Uri(providerOptions.Azure?.Endpoint ?? throw new InvalidOperationException("Azure endpoint not configured")),
                    new ApiKeyCredential(providerOptions.Azure?.ApiKey ?? throw new InvalidOperationException("Azure API key not configured")));
            });
        }
        else
        {
            // Register a dummy client for mock mode (won't be used by mock service)
            services.AddSingleton<AzureOpenAIClient>(_ =>
                new AzureOpenAIClient(
                    new Uri("http://mock"),
                    new ApiKeyCredential("mock")));
        }

        // IAzureOpenAiEmbeddingService - Uses IEmbeddingProvider via adapter
        // This allows the same service interface to work with Azure, Ollama, or Mock
        services.AddSingleton<IAzureOpenAiEmbeddingService>(serviceProvider =>
        {
            var rateLimitOptions = serviceProvider.GetRequiredService<IOptions<RateLimitOptions>>().Value;
            var embeddingProviderOptions = serviceProvider.GetRequiredService<IOptions<EmbeddingProviderOptions>>().Value;
            var provider = embeddingProviderOptions.Provider?.ToLowerInvariant() ?? "azure";

            // Inject AzureRateLimitTracker when using Reactive mode
            AzureRateLimitTracker? tracker = null;
            if (rateLimitOptions.RateLimiterMode == RateLimiterMode.Reactive)
            {
                tracker = serviceProvider.GetRequiredService<AzureRateLimitTracker>();
            }

            // If using Azure with mock mode, return mock service
            if (provider == "azure" && rateLimitOptions.UseMockEmbeddingService)
            {
                var logger = serviceProvider.GetRequiredService<ILogger<MockAzureOpenAiEmbeddingService>>();
                var options = serviceProvider.GetRequiredService<IOptions<RateLimitOptions>>();
                return new MockAzureOpenAiEmbeddingService(options, logger, tracker);
            }

            // Otherwise, use the provider-based adapter (works with Azure or Ollama)
            var providerInstance = serviceProvider.GetRequiredService<IEmbeddingProvider>();
            var adapterLogger = serviceProvider.GetRequiredService<ILogger<EmbeddingProviderAdapter>>();
            return new EmbeddingProviderAdapter(providerInstance, adapterLogger);
        });

        // Preemption Manager - Coordinates capacity between Urgent and Standard jobs
        services.AddSingleton<PreemptionManager>();

        // Urgent Pipeline - Exclusive capacity, eager cancellation
        services.AddScoped<UrgentPipeline>();

        // Standard Pipeline - Shared capacity, preemption support
        services.AddScoped<StandardPipeline>();

        // Job State Store - For Background job persistence
        // Configure SQL Server job state store options
        services.Configure<SqlServerJobStateStoreOptions>(options =>
        {
            options.ConnectionString = configuration.GetConnectionString("Hangfire");
            options.ResultRetentionDuration = configuration.GetSection("RateLimiting")
                .GetValue<TimeSpan?>("ResultRetentionDuration") ?? TimeSpan.FromHours(24);
        });

        // Use InMemoryJobStateStore for development/testing, SqlServerJobStateStore for production
        // For now, we'll use SqlServerJobStateStore if connection string is provided
        var hangfireConnectionString = configuration.GetConnectionString("Hangfire");
        if (!string.IsNullOrWhiteSpace(hangfireConnectionString))
        {
            services.AddSingleton<IJobStateStore, SqlServerJobStateStore>();
        }
        else
        {
            services.AddSingleton<IJobStateStore, InMemoryJobStateStore>();
        }

        // Background Embedding Job - Hangfire job for long-running embeddings
        services.AddTransient<BackgroundEmbeddingJob>();

        // Hybrid Orchestrator - Unified API surface
        services.AddScoped<IEmbeddingOrchestrator, HybridEmbeddingOrchestrator>();

        // Capacity Monitor - Exposes pipeline and rate limiter state
        services.AddSingleton<CapacityMonitor>();
        services.AddSingleton<ICapacityMonitor>(serviceProvider =>
            serviceProvider.GetRequiredService<CapacityMonitor>());

        return services;
    }

    /// <summary>
    /// Adds Hangfire services for background job processing.
    /// Call this from the API project to configure Hangfire with SQL Server storage.
    /// </summary>
    public static IServiceCollection AddHangfireServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Configure Hangfire with SQL Server storage
        services.AddHangfire(config => config
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            .UseSqlServerStorage(configuration.GetConnectionString("Hangfire")));

        // Add Hangfire server with custom queues
        var hangfireOptions = configuration.GetSection(HangfireOptions.SectionName).Get<HangfireOptions>()
                             ?? new HangfireOptions();

        services.AddHangfireServer(options =>
        {
            options.Queues = hangfireOptions.Queues ?? [];
            options.WorkerCount = hangfireOptions.WorkerCount;
        });

        return services;
    }

    /// <summary>
    /// Adds embedding providers (Azure OpenAI or Ollama) to the dependency injection container.
    /// Supports hard-switch configuration based on EmbeddingService:Provider setting.
    /// </summary>
    public static IServiceCollection AddEmbeddingProviders(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Configure provider options
        services.Configure<EmbeddingProviderOptions>(
            configuration.GetSection("EmbeddingService"));

        // Add validators
        services.AddSingleton<IValidateOptions<EmbeddingProviderOptions>, EmbeddingProviderOptionsValidator>();

        // Register HTTP client for Ollama with connection pool configuration
        services.AddHttpClient<OllamaEmbeddingProvider>(client =>
        {
            var options = configuration.GetSection("EmbeddingService:Ollama").Get<OllamaOptions>();
            var endpoint = options?.Endpoint ?? "http://localhost:11434";
            client.BaseAddress = new Uri(endpoint);
            client.Timeout = TimeSpan.FromSeconds(options?.TimeoutSeconds ?? 60);
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            MaxConnectionsPerServer = 200,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            EnableMultipleHttp2Connections = true
        });

        // Register IEmbeddingProvider based on configuration
        services.AddSingleton<IEmbeddingProvider>(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<EmbeddingProviderOptions>>().Value;

            // Determine provider (support legacy config fallback)
            var provider = GetProviderFromConfiguration(options, configuration);

            return provider.ToLowerInvariant() switch
            {
                "ollama" => serviceProvider.GetRequiredService<OllamaEmbeddingProvider>(),
                "azure" or _ => serviceProvider.GetRequiredService<AzureOpenAiEmbeddingProvider>()
            };
        });

        // Register concrete providers - Azure provider is registered conditionally based on configuration
        var providerConfig = configuration.GetSection("EmbeddingService").Get<EmbeddingProviderOptions>();
        var providerName = providerConfig?.Provider?.ToLowerInvariant() ?? "azure";

        if (providerName == "azure")
        {
            services.AddSingleton<AzureOpenAiEmbeddingProvider>();
        }

        // Ollama provider is always registered (it has no dependencies on Azure services)
        services.AddSingleton<OllamaEmbeddingProvider>();

        return services;
    }

    /// <summary>
    /// Determines provider from configuration.
    /// </summary>
    private static string GetProviderFromConfiguration(
        EmbeddingProviderOptions options,
        IConfiguration configuration)
    {
        // Check new configuration
        if (!string.IsNullOrWhiteSpace(options.Provider))
        {
            return options.Provider;
        }

        // Default to Azure
        return "azure";
    }
}

/// <summary>
/// Validator for RateLimitOptions.
/// </summary>
public sealed class RateLimitOptionsValidator : IValidateOptions<RateLimitOptions>
{
    public ValidateOptionsResult Validate(string? name, RateLimitOptions options)
    {
        var errors = new List<string>();

        if (options.TokensPerMinute <= 0)
        {
            errors.Add("TokensPerMinute must be greater than 0.");
        }

        if (options.RequestsPerMinute <= 0)
        {
            errors.Add("RequestsPerMinute must be greater than 0.");
        }

        if (options.BatchSize <= 0 || options.BatchSize > 96)
        {
            errors.Add("BatchSize must be between 1 and 96.");
        }

        if (options.MaxTokensPerChunk <= 0)
        {
            errors.Add("MaxTokensPerChunk must be greater than 0.");
        }

        if (options.CircuitBreakerThreshold <= 0)
        {
            errors.Add("CircuitBreakerThreshold must be greater than 0.");
        }

        if (options.MaxRetryAttempts < 0)
        {
            errors.Add("MaxRetryAttempts must be non-negative.");
        }

        if (options.MaxConcurrency <= 0)
        {
            errors.Add("MaxConcurrency must be greater than 0.");
        }

        if (options.ChannelCapacity < 1)
        {
            errors.Add("ChannelCapacity must be at least 1.");
        }

        if (options.RequestWindowSeconds < 1)
        {
            errors.Add("RequestWindowSeconds must be at least 1.");
        }

        return errors.Count > 0
            ? ValidateOptionsResult.Fail(errors)
            : ValidateOptionsResult.Success;
    }
}

/// <summary>
/// Validator for EmbeddingProviderOptions.
/// </summary>
public sealed class EmbeddingProviderOptionsValidator : IValidateOptions<EmbeddingProviderOptions>
{
    public ValidateOptionsResult Validate(string? name, EmbeddingProviderOptions options)
    {
        var errors = new List<string>();

        var validProviders = new[] { "azure", "ollama" };
        if (!validProviders.Contains(options.Provider?.ToLowerInvariant()))
        {
            errors.Add($"EmbeddingService:Provider must be one of: {string.Join(", ", validProviders)}.");
        }

        if (options.Provider?.ToLowerInvariant() == "azure")
        {
            if (options.Azure == null)
            {
                errors.Add("EmbeddingService:Azure configuration is required when Provider is 'azure'.");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(options.Azure.Endpoint))
                {
                    errors.Add("EmbeddingService:Azure:Endpoint is required.");
                }
                if (string.IsNullOrWhiteSpace(options.Azure.ApiKey))
                {
                    errors.Add("EmbeddingService:Azure:ApiKey is required.");
                }
                if (string.IsNullOrWhiteSpace(options.Azure.DeploymentName))
                {
                    errors.Add("EmbeddingService:Azure:DeploymentName is required.");
                }
            }
        }

        if (options.Provider?.ToLowerInvariant() == "ollama")
        {
            if (options.Ollama == null)
            {
                errors.Add("EmbeddingService:Ollama configuration is required when Provider is 'ollama'.");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(options.Ollama.Endpoint))
                {
                    errors.Add("EmbeddingService:Ollama:Endpoint is required.");
                }
                if (string.IsNullOrWhiteSpace(options.Ollama.Model))
                {
                    errors.Add("EmbeddingService:Ollama:Model is required.");
                }
            }
        }

        return errors.Count > 0
            ? ValidateOptionsResult.Fail(errors)
            : ValidateOptionsResult.Success;
    }
}
