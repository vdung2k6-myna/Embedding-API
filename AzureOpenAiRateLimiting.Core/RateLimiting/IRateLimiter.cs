namespace AzureOpenAiRateLimiting.Core.RateLimiting;

/// <summary>
/// Rate limiter interface for controlling request frequency.
/// Supports both predictive (TokenBucket/SlidingWindow) and reactive (header-based) rate limiting.
/// </summary>
public interface IRateLimiter
{
    /// <summary>
    /// Attempts to acquire a permit. Returns immediately with success or failure.
    /// </summary>
    bool TryAcquire();

    /// <summary>
    /// Attempts to acquire the specified number of tokens.
    /// Returns immediately with success or failure.
    /// </summary>
    bool TryAcquire(int tokenCount);

    /// <summary>
    /// Acquires a permit, waiting until one is available.
    /// Returns the time waited.
    /// </summary>
    Task<TimeSpan> AcquireAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Acquires the specified number of tokens, waiting until available.
    /// Returns the time waited.
    /// </summary>
    Task<TimeSpan> AcquireAsync(int tokenCount, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the current number of available permits.
    /// </summary>
    double GetAvailablePermits();

    /// <summary>
    /// Gets available tokens (TPM - Tokens Per Minute).
    /// For Predictive mode: returns calculated available tokens.
    /// For Reactive mode: returns Azure's reported remaining tokens.
    /// </summary>
    double GetAvailableTokens();

    /// <summary>
    /// Gets available requests (RPM - Requests Per Minute).
    /// For Predictive mode: returns calculated available requests.
    /// For Reactive mode: returns Azure's reported remaining requests.
    /// </summary>
    double GetAvailableRequests();

    /// <summary>
    /// Gets the estimated wait time for the requested tokens.
    /// </summary>
    TimeSpan GetEstimatedWaitTime(int tokenCount);

    /// <summary>
    /// Releases a permit back to the rate limiter (for rollback scenarios).
    /// </summary>
    void Release();
}
