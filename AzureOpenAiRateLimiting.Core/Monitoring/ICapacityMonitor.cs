using AzureOpenAiRateLimiting.Core.Configuration;

namespace AzureOpenAiRateLimiting.Core.Monitoring;

/// <summary>
/// Interface for monitoring rate limiter and pipeline capacity.
/// Provides read-only access to current capacity metrics.
/// </summary>
public interface ICapacityMonitor
{
    /// <summary>
    /// Gets the remaining tokens per minute (TPM) available.
    /// </summary>
    int RemainingTpm { get; }

    /// <summary>
    /// Gets the remaining requests per minute (RPM) available.
    /// </summary>
    int RemainingRpm { get; }

    /// <summary>
    /// Gets the current pipeline queue depth (number of batches waiting).
    /// </summary>
    int PipelineQueueDepth { get; }

    /// <summary>
    /// Gets the number of currently active pipeline workers.
    /// </summary>
    int ActiveWorkerCount { get; }

    /// <summary>
    /// Gets a value indicating whether the system is throttling (capacity below threshold).
    /// Returns true if RemainingTpm < MinTpmThreshold OR RemainingRpm < MinRpmThreshold.
    /// </summary>
    bool IsThrottling { get; }

    /// <summary>
    /// Gets the current rate limiter mode (Predictive or Reactive).
    /// </summary>
    RateLimiterMode RateLimiterMode { get; }
}
