using System.Threading.RateLimiting;

namespace AzureOpenAiRateLimiting.Core.RateLimiting;

/// <summary>
/// Rate limiter for embedding operations using System.Threading.RateLimiting.
/// Wraps Microsoft's rate limiter implementations for TPM and RPM limits.
/// </summary>
public sealed class EmbeddingRateLimiter : IRateLimiter, IDisposable
{
    private readonly PartitionedRateLimiter<string> _partitionedLimiter;
    private readonly int _tokensPerMinute;
    private readonly int _requestsPerMinute;

    public EmbeddingRateLimiter(
        int tokensPerMinute,
        int requestsPerMinute,
        int tokenQueueLimit = 100,
        int requestQueueLimit = 100)
    {
        _tokensPerMinute = tokensPerMinute;
        _requestsPerMinute = requestsPerMinute;

        // Use a simple approach: create separate limiters for TPM and RPM
        _partitionedLimiter = PartitionedRateLimiter.Create<string, string>(
            key => key switch
            {
                "rpm" => RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = requestsPerMinute,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 60, // 1-second segments for RPM tracking
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = requestQueueLimit
                    }),
                "tpm" => RateLimitPartition.GetTokenBucketLimiter(
                    key,
                    _ => new TokenBucketRateLimiterOptions
                    {
                        TokenLimit = tokensPerMinute,
                        TokensPerPeriod = tokensPerMinute / 6,
                        ReplenishmentPeriod = TimeSpan.FromSeconds(10),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = tokenQueueLimit
                    }),
                _ => throw new ArgumentOutOfRangeException(nameof(key), $"Unknown partition key: {key}")
            });
    }

    public bool TryAcquire()
    {
        return TryAcquire(1);
    }

    public bool TryAcquire(int tokenCount)
    {
        // Try to acquire RPM permit first
        var rpmLease = _partitionedLimiter.AttemptAcquire("rpm", 1);
        if (!rpmLease.IsAcquired)
        {
            return false;
        }

        // Then try to acquire TPM permits
        var tpmLease = _partitionedLimiter.AttemptAcquire("tpm", tokenCount);
        if (!tpmLease.IsAcquired)
        {
            rpmLease.Dispose();
            return false;
        }

        // Both acquired - dispose leases (tokens consumed)
        tpmLease.Dispose();
        rpmLease.Dispose();
        return true;
    }

    public async Task<TimeSpan> AcquireAsync(CancellationToken cancellationToken = default)
    {
        return await AcquireAsync(1, cancellationToken);
    }

    public async Task<TimeSpan> AcquireAsync(int tokenCount, CancellationToken cancellationToken = default)
    {
        var startTime = DateTime.UtcNow;

        // Acquire RPM permit first
        var rpmLease = await _partitionedLimiter.AcquireAsync("rpm", 1, cancellationToken);
        if (!rpmLease.IsAcquired)
        {
            throw new InvalidOperationException("Failed to acquire RPM rate limit permit");
        }

        try
        {
            // Then acquire TPM permit
            var tpmLease = await _partitionedLimiter.AcquireAsync("tpm", tokenCount, cancellationToken);
            if (!tpmLease.IsAcquired)
            {
                rpmLease.Dispose();
                throw new InvalidOperationException("Failed to acquire TPM rate limit permit");
            }

            // Success - dispose leases (tokens consumed)
            tpmLease.Dispose();
            rpmLease.Dispose();

            return DateTime.UtcNow - startTime;
        }
        catch
        {
            rpmLease.Dispose();
            throw;
        }
    }

    public double GetAvailablePermits()
    {
        // Get statistics from both partitions
        var rpmStats = _partitionedLimiter.GetStatistics("rpm");
        var tpmStats = _partitionedLimiter.GetStatistics("tpm");

        var availableRequests = rpmStats?.CurrentAvailablePermits ?? 0;
        var availableTokens = tpmStats?.CurrentAvailablePermits ?? 0;

        return Math.Min(availableTokens, availableRequests);
    }

    /// <summary>
    /// Gets available tokens (TPM limit).
    /// </summary>
    public double GetAvailableTokens()
    {
        var stats = _partitionedLimiter.GetStatistics("tpm");
        return stats?.CurrentAvailablePermits ?? 0;
    }

    /// <summary>
    /// Gets available requests (RPM limit).
    /// </summary>
    public double GetAvailableRequests()
    {
        var stats = _partitionedLimiter.GetStatistics("rpm");
        return stats?.CurrentAvailablePermits ?? 0;
    }

    public TimeSpan GetEstimatedWaitTime(int tokenCount)
    {
        var rpmStats = _partitionedLimiter.GetStatistics("rpm");
        var tpmStats = _partitionedLimiter.GetStatistics("tpm");

        // Check if already available
        if ((rpmStats?.CurrentAvailablePermits ?? 0) >= 1 &&
            (tpmStats?.CurrentAvailablePermits ?? 0) >= tokenCount)
        {
            return TimeSpan.Zero;
        }

        // Rough estimate based on window
        return TimeSpan.FromMilliseconds(100);
    }

    /// <summary>
    /// Gets the current utilization as percentages (0-100).
    /// Returns (tpmUtilization, rpmUtilization).
    /// </summary>
    public (double tpmUtilization, double rpmUtilization) GetUtilization()
    {
        var rpmStats = _partitionedLimiter.GetStatistics("rpm");
        var tpmStats = _partitionedLimiter.GetStatistics("tpm");

        // Use the configured limits as the baseline for utilization calculation
        var tpmUtilization = _tokensPerMinute > 0
            ? 100.0 * (1.0 - (double)(tpmStats?.CurrentAvailablePermits ?? 0) / _tokensPerMinute)
            : 0;

        var rpmUtilization = _requestsPerMinute > 0
            ? 100.0 * (1.0 - (double)(rpmStats?.CurrentAvailablePermits ?? 0) / _requestsPerMinute)
            : 0;

        return (tpmUtilization, rpmUtilization);
    }

    public void Release()
    {
        // With RateLimitLease pattern using AttemptAcquire/AcquireAsync,
        // resources are consumed on disposal, not released.
        // This method is maintained for interface compatibility.
    }

    public void Dispose()
    {
        _partitionedLimiter?.Dispose();
    }
}
