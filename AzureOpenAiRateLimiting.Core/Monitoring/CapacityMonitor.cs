using AzureOpenAiRateLimiting.Core.Configuration;
using AzureOpenAiRateLimiting.Core.RateLimiting;
using Microsoft.Extensions.Options;

namespace AzureOpenAiRateLimiting.Core.Monitoring;

/// <summary>
/// Implementation of ICapacityMonitor that reads from IRateLimiter.
/// Uses thread-safe access to current capacity. Works with both Predictive (EmbeddingRateLimiter)
/// and Reactive (AzureRateLimitTracker) rate limiting modes.
/// </summary>
public sealed class CapacityMonitor : ICapacityMonitor
{
    private readonly IRateLimiter _rateLimiter;
    private readonly IOptions<RateLimitOptions> _options;

    public CapacityMonitor(
        IRateLimiter rateLimiter,
        IOptions<RateLimitOptions> options)
    {
        _rateLimiter = rateLimiter;
        _options = options;
    }

    /// <inheritdoc/>
    public int RemainingTpm => (int)_rateLimiter.GetAvailableTokens();

    /// <inheritdoc/>
    public int RemainingRpm => (int)_rateLimiter.GetAvailableRequests();

    /// <summary>
    /// Gets the current rate limiter mode (Predictive or Reactive).
    /// </summary>
    public RateLimiterMode RateLimiterMode => _options.Value.RateLimiterMode;

    /// <summary>
    /// Pipeline queue depth is no longer tracked (deprecated with old pipeline).
    /// Always returns 0.
    /// </summary>
    public int PipelineQueueDepth => 0;

    /// <summary>
    /// Active worker count is no longer tracked (deprecated with old pipeline).
    /// Always returns 0.
    /// </summary>
    public int ActiveWorkerCount => 0;

    /// <summary>
    /// Checks if capacity is below threshold (throttling condition).
    /// Returns true if RemainingTpm < MinTpmThreshold OR RemainingRpm < MinRpmThreshold.
    /// </summary>
    public bool IsThrottling => RemainingTpm < _options.Value.MinTpmThreshold ||
                              RemainingRpm < _options.Value.MinRpmThreshold;
}
