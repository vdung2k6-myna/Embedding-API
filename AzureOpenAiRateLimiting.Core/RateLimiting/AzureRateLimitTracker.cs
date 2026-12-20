using System.Diagnostics;
using AzureOpenAiRateLimiting.Core.Telemetry;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AzureOpenAiRateLimiting.Core.RateLimiting;

/// <summary>
/// Rate limiter that tracks Azure's actual rate limits from response headers.
/// Uses real-time data from Azure OpenAI API responses instead of prediction.
/// </summary>
public sealed class AzureRateLimitTracker : IRateLimiter, IDisposable
{
    // Use long for Interlocked operations on timestamp
    private long _remainingTokens = int.MaxValue;
    private long _remainingRequests = int.MaxValue;
    private long _lastUpdateTicks = DateTime.MinValue.Ticks;
    private readonly int _defaultTokensPerMinute;
    private readonly int _defaultRequestsPerMinute;

    private readonly ILogger<AzureRateLimitTracker> _logger;

    public AzureRateLimitTracker(
        int defaultTokensPerMinute = 10000,
        int defaultRequestsPerMinute = 100,
        ILogger<AzureRateLimitTracker>? logger = null)
    {
        _defaultTokensPerMinute = defaultTokensPerMinute;
        _defaultRequestsPerMinute = defaultRequestsPerMinute;
        _logger = logger ?? NullLogger<AzureRateLimitTracker>.Instance;

        // Start with conservative defaults until we get real data from Azure
        _remainingTokens = defaultTokensPerMinute;
        _remainingRequests = defaultRequestsPerMinute;
    }

    /// <summary>
    /// Gets the last update time from ticks.
    /// </summary>
    private DateTime LastUpdate => new DateTime(Interlocked.Read(ref _lastUpdateTicks), DateTimeKind.Utc);

    /// <summary>
    /// Updates rate limits from Azure response headers.
    /// Call this after every successful API response.
    /// </summary>
    public void UpdateFromHeaders(int remainingTokens, int remainingRequests)
    {
        Interlocked.Exchange(ref _remainingTokens, remainingTokens);
        Interlocked.Exchange(ref _remainingRequests, remainingRequests);
        Interlocked.Exchange(ref _lastUpdateTicks, DateTime.UtcNow.Ticks);

        _logger.LogDebug(
            "Updated rate limits from Azure: {RemainingTpm} TPM, {RemainingRpm} RPM remaining",
            remainingTokens, remainingRequests);

        // Add event to current activity if available
        Activity.Current?.AddRateLimitUpdateEvent(remainingTokens, remainingRequests);
    }

    /// <summary>
    /// Updates rate limits from Azure response headers with nullable values.
    /// Only updates if values are provided (not null).
    /// </summary>
    public void UpdateFromHeaders(int? remainingTokens, int? remainingRequests)
    {
        if (remainingTokens.HasValue && remainingRequests.HasValue)
        {
            UpdateFromHeaders(remainingTokens.Value, remainingRequests.Value);
        }
        else if (remainingTokens.HasValue)
        {
            UpdateRemainingTokens(remainingTokens.Value);
        }
        else if (remainingRequests.HasValue)
        {
            UpdateRemainingRequests(remainingRequests.Value);
        }
    }

    /// <summary>
    /// Updates only the remaining tokens value.
    /// </summary>
    public void UpdateRemainingTokens(int remainingTokens)
    {
        Interlocked.Exchange(ref _remainingTokens, remainingTokens);
        Interlocked.Exchange(ref _lastUpdateTicks, DateTime.UtcNow.Ticks);

        _logger.LogDebug("Updated remaining tokens: {RemainingTpm}", remainingTokens);
    }

    /// <summary>
    /// Updates only the remaining requests value.
    /// </summary>
    public void UpdateRemainingRequests(int remainingRequests)
    {
        Interlocked.Exchange(ref _remainingRequests, remainingRequests);
        Interlocked.Exchange(ref _lastUpdateTicks, DateTime.UtcNow.Ticks);

        _logger.LogDebug("Updated remaining requests: {RemainingRpm}", remainingRequests);
    }

    /// <summary>
    /// Gets the current remaining tokens and requests.
    /// </summary>
    public (int remainingTokens, int remainingRequests) GetRemaining()
    {
        return ((int)Interlocked.Read(ref _remainingTokens), (int)Interlocked.Read(ref _remainingRequests));
    }

    /// <summary>
    /// Checks if we have received any rate limit data from Azure yet.
    /// </summary>
    public bool HasReceivedData => Interlocked.Read(ref _lastUpdateTicks) != DateTime.MinValue.Ticks;

    /// <summary>
    /// Checks if the rate limit data is stale (older than 1 minute).
    /// Azure limits reset per minute.
    /// </summary>
    public bool IsDataStale =>
        HasReceivedData &&
        DateTime.UtcNow - LastUpdate > TimeSpan.FromMinutes(1);

    /// <summary>
    /// Checks if we can make a request with the given token count.
    /// Non-blocking - just checks current state.
    /// </summary>
    public bool CanAcquire(int tokenCount)
    {
        // If we haven't received any headers yet, use defaults
        if (!HasReceivedData)
            return true;

        // Check if data is stale (older than 1 minute) - Azure limits reset per minute
        if (IsDataStale)
        {
            _logger.LogDebug("Rate limit data is stale, assuming limits reset");
            return true;
        }

        return Interlocked.Read(ref _remainingRequests) >= 1 &&
               Interlocked.Read(ref _remainingTokens) >= tokenCount;
    }

    /// <inheritdoc />
    public bool TryAcquire()
    {
        return TryAcquire(1);
    }

    /// <inheritdoc />
    public bool TryAcquire(int tokenCount)
    {
        if (!CanAcquire(tokenCount))
            return false;

        // Atomically decrement our tracked values
        // These will be corrected on the next Azure response
        Interlocked.Decrement(ref _remainingRequests);
        Interlocked.Add(ref _remainingTokens, -tokenCount);

        return true;
    }

    /// <inheritdoc />
    public async Task<TimeSpan> AcquireAsync(CancellationToken cancellationToken = default)
    {
        return await AcquireAsync(1, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<TimeSpan> AcquireAsync(int tokenCount, CancellationToken cancellationToken = default)
    {
        using var activity = AzureOpenAiRateLimiting.Core.Telemetry.Telemetry.RateLimit.StartActivity("RateLimit.Acquire");
        activity?.SetTag("rate_limit.tokens_requested", tokenCount);
        activity?.SetTag("rate_limit.remaining.initial.tpm", GetAvailableTokens());
        activity?.SetTag("rate_limit.remaining.initial.rpm", GetAvailableRequests());

        var startTime = DateTime.UtcNow;
        var waitLoops = 0;

        while (!CanAcquire(tokenCount))
        {
            waitLoops++;
            // Calculate time until potential reset
            var timeSinceUpdate = DateTime.UtcNow - LastUpdate;
            var remainingTime = TimeSpan.FromMinutes(1) - timeSinceUpdate;
            var delay = remainingTime > TimeSpan.Zero ? remainingTime : TimeSpan.FromSeconds(5);

            _logger.LogWarning(
                "Rate limit approaching (TPM: {RemainingTpm}, RPM: {RemainingRpm}). "
                + "Waiting {DelayMs}ms for reset...",
                Interlocked.Read(ref _remainingTokens),
                Interlocked.Read(ref _remainingRequests),
                delay.TotalMilliseconds);

            await Task.Delay(delay, cancellationToken);
        }

        var waitTime = DateTime.UtcNow - startTime;

        // Atomically decrement our tracked values
        Interlocked.Decrement(ref _remainingRequests);
        Interlocked.Add(ref _remainingTokens, -tokenCount);

        activity?.SetTag("rate_limit.wait_ms", waitTime.TotalMilliseconds);
        activity?.SetTag("rate_limit.wait_loops", waitLoops);
        activity?.SetTag("rate_limit.remaining.final.tpm", GetAvailableTokens());
        activity?.SetTag("rate_limit.remaining.final.rpm", GetAvailableRequests());
        activity?.SetStatus(ActivityStatusCode.Ok);

        return waitTime;
    }

    /// <inheritdoc />
    public double GetAvailablePermits()
    {
        return Math.Min(Interlocked.Read(ref _remainingTokens), Interlocked.Read(ref _remainingRequests));
    }

    /// <summary>
    /// Gets available tokens (TPM remaining).
    /// </summary>
    public double GetAvailableTokens()
    {
        return Interlocked.Read(ref _remainingTokens);
    }

    /// <summary>
    /// Gets available requests (RPM remaining).
    /// </summary>
    public double GetAvailableRequests()
    {
        return Interlocked.Read(ref _remainingRequests);
    }

    /// <inheritdoc />
    public TimeSpan GetEstimatedWaitTime(int tokenCount)
    {
        if (CanAcquire(tokenCount))
            return TimeSpan.Zero;

        // Estimate based on when limits might reset
        if (HasReceivedData)
        {
            var timeSinceUpdate = DateTime.UtcNow - LastUpdate;
            var remainingTime = TimeSpan.FromMinutes(1) - timeSinceUpdate;
            return remainingTime > TimeSpan.Zero ? remainingTime : TimeSpan.FromSeconds(5);
        }

        return TimeSpan.FromSeconds(5);
    }

    /// <summary>
    /// Gets utilization percentage (0-100) based on default limits.
    /// Returns (tpmUtilization, rpmUtilization).
    /// </summary>
    public (double tpmUtilization, double rpmUtilization) GetUtilization()
    {
        var remainingTokens = Interlocked.Read(ref _remainingTokens);
        var remainingRequests = Interlocked.Read(ref _remainingRequests);

        // Calculate utilization based on defaults
        // (lower remaining = higher utilization)
        var tpmUtilization = _defaultTokensPerMinute > 0
            ? 100.0 * (1.0 - (double)remainingTokens / _defaultTokensPerMinute)
            : 0;

        var rpmUtilization = _defaultRequestsPerMinute > 0
            ? 100.0 * (1.0 - (double)remainingRequests / _defaultRequestsPerMinute)
            : 0;

        // Clamp to 0-100 range
        tpmUtilization = Math.Clamp(tpmUtilization, 0, 100);
        rpmUtilization = Math.Clamp(rpmUtilization, 0, 100);

        return (tpmUtilization, rpmUtilization);
    }

    /// <inheritdoc />
    public void Release()
    {
        // With reactive rate limiting, we don't manually release
        // Azure's actual limits are the source of truth
        // This method is maintained for interface compatibility
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // Nothing to dispose
    }
}
