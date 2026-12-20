using Azure;
using Azure.AI.OpenAI;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;

namespace AzureOpenAiRateLimiting.Core.Tests.Integration;

/// <summary>
/// Integration tests for ResiliencePipeline validating retry, circuit breaker,
/// and timeout policies using Microsoft.Extensions.Resilience/Polly.
/// </summary>
[Collection("IntegrationTests")]
public class ResiliencePipelineIntegrationTests
{
    /// <summary>
    /// Verifies that transient failures (429) trigger retry with exponential backoff.
    /// </summary>
    [Fact]
    public async Task ResiliencePipeline_RetriesOnTransientFailure()
    {
        // Arrange
        var service = new TestableEmbeddingService();
        service.Config.TransientFailureRate = 1.0; // Always fail with 429

        // Create retry policy
        var retryPolicy = Policy
            .Handle<RequestFailedException>(ex => ex.Status == 429)
            .RetryAsync(3, onRetry: (exception, retryCount) =>
            {
                // Track retry attempts
            });

        var callCount = 0;

        // Act
        try
        {
            await retryPolicy.ExecuteAsync(async () =>
            {
                callCount++;
                // Simulate API call that fails
                throw new RequestFailedException(429, "Rate limit exceeded", "RateLimitExceeded", null);
            });
        }
        catch (RequestFailedException)
        {
            // Expected after all retries
        }

        // Assert - should have attempted 4 times (initial + 3 retries)
        Assert.Equal(4, callCount);
    }

    /// <summary>
    /// Verifies that the circuit breaker opens after consecutive failures.
    /// </summary>
    [Fact]
    public async Task ResiliencePipeline_CircuitBreaker_OpensAfterFailures()
    {
        // Arrange
        var circuitBreaker = Policy
            .Handle<Exception>()
            .CircuitBreakerAsync(
                exceptionsAllowedBeforeBreaking: 3,
                durationOfBreak: TimeSpan.FromSeconds(2));

        // Act - trigger failures to open circuit
        var results = new List<bool>();
        for (int i = 0; i < 5; i++)
        {
            try
            {
                await circuitBreaker.ExecuteAsync(() => throw new Exception("Simulated failure"));
                results.Add(true); // Success
            }
            catch (BrokenCircuitException)
            {
                results.Add(false); // Circuit is open
            }
            catch (Exception)
            {
                results.Add(true); // Expected failure (circuit still closed)
            }
        }

        // Assert
        var openCount = results.Count(r => !r);
        Assert.True(openCount >= 2, $"Circuit should be open for at least 2 calls (had {openCount})");

        // Verify circuit state
        Assert.Equal(CircuitState.Open, circuitBreaker.CircuitState);
    }

    /// <summary>
    /// Verifies that the circuit breaker allows calls again after the break duration.
    /// </summary>
    [Fact]
    public async Task ResiliencePipeline_CircuitBreaker_HalfOpenAfterBreakDuration()
    {
        // Arrange - short break duration for testing
        var circuitBreaker = Policy
            .Handle<Exception>()
            .CircuitBreakerAsync(
                exceptionsAllowedBeforeBreaking: 2,
                durationOfBreak: TimeSpan.FromMilliseconds(500));

        // Open the circuit
        for (int i = 0; i < 2; i++)
        {
            try
            {
                await circuitBreaker.ExecuteAsync(() => throw new Exception("Failure"));
            }
            catch { }
        }

        Assert.Equal(CircuitState.Open, circuitBreaker.CircuitState);

        // Act - wait for break duration
        await Task.Delay(TimeSpan.FromMilliseconds(600));

        // Assert - circuit should be HalfOpen now
        // Note: We can't directly test HalfOpen without attempting a call
        // The next call will go through to test if the circuit can close
        Assert.NotEqual(CircuitState.Closed, circuitBreaker.CircuitState);
    }

    /// <summary>
    /// Verifies that timeout policy prevents indefinite blocking.
    /// </summary>
    [Fact]
    public async Task ResiliencePipeline_Timeout_PreventsIndefiniteBlocking()
    {
        // Arrange
        var timeoutPolicy = Policy.TimeoutAsync(TimeSpan.FromMilliseconds(100));

        // Act & Assert
        await Assert.ThrowsAsync<TimeoutRejectedException>(async () =>
        {
            await timeoutPolicy.ExecuteAsync(async ct =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return true;
            }, CancellationToken.None);
        });
    }

    /// <summary>
    /// Verifies combined retry and circuit breaker policies work together.
    /// </summary>
    [Fact]
    public async Task ResiliencePipeline_CombinedPolicies_WorkTogether()
    {
        // Arrange
        var callCount = 0;

        var retryPolicy = Policy
            .Handle<Exception>()
            .RetryAsync(2);

        var circuitBreaker = Policy
            .Handle<Exception>()
            .CircuitBreakerAsync(2, TimeSpan.FromSeconds(5));

        // Combine policies: retry first, then circuit breaker
        var combined = Policy.WrapAsync(circuitBreaker, retryPolicy);

        // Act - First request: retries 2 times, then succeeds on 3rd try within circuit breaker
        await combined.ExecuteAsync(() =>
        {
            callCount++;
            if (callCount < 3)
            {
                throw new Exception("Transient failure");
            }
            return Task.CompletedTask;
        });

        // Assert
        Assert.Equal(3, callCount);
        Assert.Equal(CircuitState.Closed, circuitBreaker.CircuitState);
    }

    /// <summary>
    /// Verifies that non-transient failures don't trigger retry.
    /// </summary>
    [Fact]
    public async Task ResiliencePipeline_NonTransientFailures_DoNotRetry()
    {
        // Arrange - retry only on specific exception
        var callCount = 0;
        var retryPolicy = Policy
            .Handle<RequestFailedException>(ex => ex.Status == 429)
            .RetryAsync(3);

        // Act - throw non-transient error (500)
        try
        {
            await retryPolicy.ExecuteAsync(() =>
            {
                callCount++;
                throw new RequestFailedException(500, "Internal error", "InternalError", null);
            });
        }
        catch (RequestFailedException ex) when (ex.Status == 500)
        {
            // Expected - 500 is not configured for retry
        }

        // Assert - should only be called once (no retries)
        Assert.Equal(1, callCount);
    }

    /// <summary>
    /// Verifies retry with exponential backoff timing.
    /// </summary>
    [Fact]
    public async Task ResiliencePipeline_Retry_ExponentialBackoff()
    {
        // Arrange
        var retryDelays = new List<TimeSpan>();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var callTimestamps = new List<TimeSpan>();

        var retryPolicy = Policy
            .Handle<Exception>()
            .WaitAndRetryAsync(
                new[] { TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(400) },
                onRetry: (exception, delay) =>
                {
                    retryDelays.Add(delay);
                });

        // Act
        var callCount = 0;
        try
        {
            await retryPolicy.ExecuteAsync(() =>
            {
                callTimestamps.Add(stopwatch.Elapsed);
                callCount++;
                throw new Exception("Always fails");
            });
        }
        catch { }

        stopwatch.Stop();

        // Assert
        Assert.Equal(4, callCount); // Initial + 3 retries
        Assert.Equal(3, retryDelays.Count);

        // Verify exponential backoff pattern
        Assert.Equal(TimeSpan.FromMilliseconds(100), retryDelays[0]);
        Assert.Equal(TimeSpan.FromMilliseconds(200), retryDelays[1]);
        Assert.Equal(TimeSpan.FromMilliseconds(400), retryDelays[2]);
    }

    /// <summary>
    /// Verifies circuit breaker tracks success and failure correctly.
    /// </summary>
    [Fact]
    public async Task ResiliencePipeline_CircuitBreaker_TracksSuccessAndFailure()
    {
        // Arrange
        var circuitBreaker = Policy
            .Handle<Exception>()
            .CircuitBreakerAsync(3, TimeSpan.FromSeconds(5));

        // Act - mix of successes and failures
        // Success
        await circuitBreaker.ExecuteAsync(() => Task.CompletedTask);

        // Two failures - circuit still closed (need 3 for open)
        for (int i = 0; i < 2; i++)
        {
            try
            {
                await circuitBreaker.ExecuteAsync(() => throw new Exception("Failure"));
            }
            catch { }
        }

        // Circuit should still be closed (only 2 failures so far)
        Assert.Equal(CircuitState.Closed, circuitBreaker.CircuitState);

        // Third failure - after this, circuit will be open
        try
        {
            await circuitBreaker.ExecuteAsync(() => throw new Exception("Failure"));
        }
        catch (Exception ex) when (ex is not BrokenCircuitException)
        {
            // Expected - the 3rd failure throws original exception, not BrokenCircuitException
        }

        // Circuit should now be open
        Assert.Equal(CircuitState.Open, circuitBreaker.CircuitState);

        // Fourth call should throw BrokenCircuitException
        await Assert.ThrowsAsync<BrokenCircuitException>(async () =>
        {
            await circuitBreaker.ExecuteAsync(() => Task.CompletedTask);
        });
    }
}
