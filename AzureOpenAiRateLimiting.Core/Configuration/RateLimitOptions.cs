namespace AzureOpenAiRateLimiting.Core.Configuration;

/// <summary>
/// Rate limiter mode selection.
/// </summary>
public enum RateLimiterMode
{
    /// <summary>
    /// Predictive rate limiting using System.Threading.RateLimiting.
    /// Uses TokenBucket for TPM and SlidingWindow for RPM based on configured limits.
    /// Good for: Multi-service scenarios, strict client-side limits, when Azure headers are unavailable.
    /// </summary>
    Predictive,

    /// <summary>
    /// Reactive rate limiting using Azure's actual rate limit headers.
    /// Reads x-ratelimit-remaining-tokens and x-ratelimit-remaining-requests from API responses.
    /// Good for: Maximizing throughput, using actual Azure capacity, simpler configuration.
    /// </summary>
    Reactive
}

public sealed record RateLimitOptions
{
    public const string SectionName = "RateLimiting";

    /// <summary>
    /// Rate limiter mode: Predictive or Reactive.
    /// Predictive: Uses System.Threading.RateLimiting with configured limits.
    /// Reactive: Uses Azure's actual rate limit headers from API responses.
    /// Default: Predictive
    /// </summary>
    public RateLimiterMode RateLimiterMode { get; init; } = RateLimiterMode.Predictive;

    /// <summary>Requests per minute limit (RPM) - Azure OpenAI rate limit</summary>
    public int RequestsPerMinute { get; init; } = 900;

    /// <summary>Tokens per minute limit (TPM) - Azure OpenAI rate limit</summary>
    public int TokensPerMinute { get; init; } = 150000;

    /// <summary>Batch size for embedding requests (max texts per API call)</summary>
    public int BatchSize { get; init; } = 16;

    /// <summary>Maximum tokens per chunk</summary>
    public int MaxTokensPerChunk { get; init; } = 600;

    // Retry Queue Configuration

    /// <summary>Maximum retry attempts before moving to dead letter queue</summary>
    public int MaxRetryAttempts { get; init; } = 5;

    // Circuit Breaker Configuration

    /// <summary>Circuit breaker threshold - failures before opening</summary>
    public int CircuitBreakerThreshold { get; init; } = 5;

    /// <summary>Circuit breaker cooldown in seconds before half-open</summary>
    public int CircuitBreakerCooldownSeconds { get; init; } = 30;

    // Concurrency Configuration

    /// <summary>Maximum concurrent embedding requests</summary>
    public int MaxConcurrency { get; init; } = 5;

    // Pipeline Configuration

    /// <summary>Channel capacity for the pipeline (bounded channel)</summary>
    public int ChannelCapacity { get; init; } = 200;

    /// <summary>
    /// Maximum degree of parallelism for the UrgentPipeline.
    /// Controls how many urgent jobs can execute concurrently.
    /// Higher values increase throughput but also memory usage.
    /// Rate limiting still applies regardless of this setting.
    /// Default: 5
    /// </summary>
    public int UrgentPipelineParallelism { get; init; } = 5;

    // Capacity Threshold Configuration

    /// <summary>Minimum TPM threshold - requests are rejected if RemainingTpm falls below this value</summary>
    public int MinTpmThreshold { get; init; } = 5000;

    /// <summary>Minimum RPM threshold - requests are rejected if RemainingRpm falls below this value</summary>
    public int MinRpmThreshold { get; init; } = 10;

    // Result Storage Configuration

    /// <summary>Duration to retain embedding results in memory before eviction</summary>
    public TimeSpan ResultRetentionDuration { get; init; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Checkpoint interval for background jobs - saves state every N chunks.
    /// Enables resume after interruption. Default: 100 chunks.
    /// </summary>
    public int CheckpointInterval { get; init; } = 100;

    // Rate Limiting Window Configuration

    /// <summary>
    /// Evaluation window in seconds for RPM rate limiting.
    /// Azure OpenAI uses micro-windows (typically 1-10 seconds).
    /// Default: 10 seconds
    /// </summary>
    public int RequestWindowSeconds { get; init; } = 10;

    // Embedding Service Configuration

    /// <summary>
    /// When true, uses MockAzureOpenAiEmbeddingService instead of real Azure OpenAI client.
    /// Useful for testing without Azure credentials. Default: false
    /// </summary>
    public bool UseMockEmbeddingService { get; init; } = false;

    // Mock Service Configuration (only applies when UseMockEmbeddingService = true)

    /// <summary>
    /// Simulate Azure's sliding window rate limiting behavior.
    /// When true, the mock uses configurable micro-windows like real Azure.
    /// Default: true
    /// </summary>
    public bool MockSimulateSlidingWindows { get; init; } = true;

    /// <summary>
    /// Window size in seconds for mock rate limit evaluation.
    /// Azure typically uses 10-second micro-windows.
    /// Default: 10 seconds
    /// </summary>
    public int MockWindowSizeSeconds { get; init; } = 10;

    /// <summary>
    /// Minimum simulated latency in milliseconds for mock responses.
    /// Default: 50ms
    /// </summary>
    public int MockMinLatencyMs { get; init; } = 50;

    /// <summary>
    /// Maximum simulated latency in milliseconds for mock responses.
    /// Default: 200ms
    /// </summary>
    public int MockMaxLatencyMs { get; init; } = 200;
}
