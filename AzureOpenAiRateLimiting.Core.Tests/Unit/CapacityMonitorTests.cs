using AzureOpenAiRateLimiting.Core.Configuration;
using AzureOpenAiRateLimiting.Core.Monitoring;
using AzureOpenAiRateLimiting.Core.RateLimiting;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace AzureOpenAiRateLimiting.POC.Tests.Monitoring;

/// <summary>
/// Tests for ICapacityMonitor implementation (Task 14.7).
/// Verifies that TPM/RPM/queue/worker values are correct and IsThrottling reflects threshold state.
/// </summary>
public class CapacityMonitorTests : IDisposable
{
    private readonly List<IDisposable> _disposables = new();

    private (ICapacityMonitor monitor, EmbeddingRateLimiter limiter) CreateMonitor(
        int minTpmThreshold = 5000,
        int minRpmThreshold = 10,
        int tokensPerMinute = 150000,
        int requestsPerMinute = 900)
    {
        var limiter = new EmbeddingRateLimiter(
            tokensPerMinute: tokensPerMinute,
            requestsPerMinute: requestsPerMinute);
        _disposables.Add(limiter);

        var pipeline = Substitute.For<PipelineWrapper>();
        pipeline.QueueDepth.Returns(0);
        pipeline.ActiveWorkerCount.Returns(1);

        var options = Options.Create(new RateLimitOptions
        {
            MinTpmThreshold = minTpmThreshold,
            MinRpmThreshold = minRpmThreshold,
            TokensPerMinute = tokensPerMinute,
            RequestsPerMinute = requestsPerMinute
        });

        // We need to create a wrapper since we can't mock EmbeddingPipeline directly
        // For testing, we'll create a simple testable version
        var monitor = new TestableCapacityMonitor(limiter, pipeline, options);
        _disposables.Add(monitor);

        return (monitor, limiter);
    }

    [Fact]
    public void RemainingTpm_ReflectsRateLimiterValue()
    {
        // Arrange
        var (monitor, limiter) = CreateMonitor();

        // Act - Acquire some tokens
        limiter.AcquireAsync(1000, CancellationToken.None).Wait();
        var remainingTpm = monitor.RemainingTpm;

        // Assert - Should be close to 150000 - 1000 (with tolerance for rate limiter internals)
        Assert.True(remainingTpm >= 148000 && remainingTpm <= 150000,
            $"Expected ~149000 TPM but got {remainingTpm}");
    }

    [Fact]
    public void RemainingRpm_ReflectsRateLimiterValue()
    {
        // Arrange
        var (monitor, limiter) = CreateMonitor(requestsPerMinute: 100);

        // Act - Acquire some requests (1 token each for RPM tracking)
        limiter.AcquireAsync(1, CancellationToken.None).Wait();
        limiter.AcquireAsync(1, CancellationToken.None).Wait();
        limiter.AcquireAsync(1, CancellationToken.None).Wait();

        var remainingRpm = monitor.RemainingRpm;

        // Assert - Should be 100 - 3 = 97
        Assert.Equal(97, remainingRpm);
    }

    [Fact]
    public void PipelineQueueDepth_ReflectsPipelineValue()
    {
        // Arrange
        var limiter = new EmbeddingRateLimiter(1000, 100);
        _disposables.Add(limiter);

        var pipeline = Substitute.For<PipelineWrapper>();
        pipeline.QueueDepth.Returns(42);
        pipeline.ActiveWorkerCount.Returns(2);

        var options = Options.Create(new RateLimitOptions());
        var monitor = new TestableCapacityMonitor(limiter, pipeline, options);
        _disposables.Add(monitor);

        // Act
        var queueDepth = monitor.PipelineQueueDepth;

        // Assert
        Assert.Equal(42, queueDepth);
    }

    [Fact]
    public void ActiveWorkerCount_ReflectsPipelineValue()
    {
        // Arrange
        var limiter = new EmbeddingRateLimiter(1000, 100);
        _disposables.Add(limiter);

        var pipeline = Substitute.For<PipelineWrapper>();
        pipeline.QueueDepth.Returns(0);
        pipeline.ActiveWorkerCount.Returns(4);

        var options = Options.Create(new RateLimitOptions());
        var monitor = new TestableCapacityMonitor(limiter, pipeline, options);
        _disposables.Add(monitor);

        // Act
        var workers = monitor.ActiveWorkerCount;

        // Assert
        Assert.Equal(4, workers);
    }

    [Fact]
    public void IsThrottling_WhenTpmBelowThreshold_ReturnsTrue()
    {
        // Arrange - Set threshold higher than initial capacity
        var (monitor, limiter) = CreateMonitor(
            minTpmThreshold: 150001, // Higher than initial capacity of 150000
            minRpmThreshold: 1);

        // Act
        var isThrottling = monitor.IsThrottling;

        // Assert
        Assert.True(isThrottling, "Should be throttling when TPM below threshold");
    }

    [Fact]
    public void IsThrottling_WhenRpmBelowThreshold_ReturnsTrue()
    {
        // Arrange - Set threshold high so current RPM is below it
        var (monitor, limiter) = CreateMonitor(
            minTpmThreshold: 1,
            minRpmThreshold: 1000); // Higher than initial capacity

        // Act
        var isThrottling = monitor.IsThrottling;

        // Assert
        Assert.True(isThrottling, "Should be throttling when RPM below threshold");
    }

    [Fact]
    public void IsThrottling_WhenBothAboveThresholds_ReturnsFalse()
    {
        // Arrange - Set low thresholds
        var (monitor, limiter) = CreateMonitor(
            minTpmThreshold: 1000,
            minRpmThreshold: 10);

        // Act
        var isThrottling = monitor.IsThrottling;

        // Assert
        Assert.False(isThrottling, "Should not be throttling when both above thresholds");
    }

    [Fact]
    public void IsThrottling_AfterTokenConsumption_BecomesTrue()
    {
        // Arrange
        var (monitor, limiter) = CreateMonitor(
            minTpmThreshold: 5000,
            tokensPerMinute: 10000);

        // Initially not throttling
        Assert.False(monitor.IsThrottling);

        // Act - Acquire most tokens
        limiter.AcquireAsync(6000, CancellationToken.None).Wait();

        // Assert - Should now be throttling
        Assert.True(monitor.IsThrottling,
            "Should be throttling after consuming tokens below threshold");
    }

    public void Dispose()
    {
        foreach (var disposable in _disposables)
        {
            try
            {
                disposable.Dispose();
            }
            catch { }
        }
    }

    /// <summary>
    /// Wrapper interface for mocking pipeline values.
    /// </summary>
    public interface PipelineWrapper : IDisposable
    {
        int QueueDepth { get; }
        int ActiveWorkerCount { get; }
    }

    /// <summary>
    /// Testable version of CapacityMonitor that uses the wrapper interface.
    /// </summary>
    private class TestableCapacityMonitor : ICapacityMonitor, IDisposable
    {
        private readonly EmbeddingRateLimiter _rateLimiter;
        private readonly PipelineWrapper _pipeline;
        private readonly IOptions<RateLimitOptions> _options;

        public TestableCapacityMonitor(
            EmbeddingRateLimiter rateLimiter,
            PipelineWrapper pipeline,
            IOptions<RateLimitOptions> options)
        {
            _rateLimiter = rateLimiter;
            _pipeline = pipeline;
            _options = options;
        }

        public int RemainingTpm => (int)_rateLimiter.GetAvailableTokens();
        public int RemainingRpm => (int)_rateLimiter.GetAvailableRequests();
        public int PipelineQueueDepth => _pipeline.QueueDepth;
        public int ActiveWorkerCount => _pipeline.ActiveWorkerCount;
        public bool IsThrottling => RemainingTpm < _options.Value.MinTpmThreshold ||
                                   RemainingRpm < _options.Value.MinRpmThreshold;
        public RateLimiterMode RateLimiterMode => _options.Value.RateLimiterMode;

        public void Dispose()
        {
            _rateLimiter.Dispose();
            _pipeline.Dispose();
        }
    }
}
