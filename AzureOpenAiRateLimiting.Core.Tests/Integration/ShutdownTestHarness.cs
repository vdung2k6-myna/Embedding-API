using System.Diagnostics;

namespace AzureOpenAiRateLimiting.Core.Tests.Integration;

/// <summary>
/// Test harness for validating graceful shutdown behavior.
/// Provides utilities for testing shutdown under various load conditions.
/// </summary>
public class ShutdownTestHarness
{
    private readonly Stopwatch _shutdownStopwatch = new();

    /// <summary>
    /// Configuration for shutdown testing.
    /// </summary>
    public ShutdownConfiguration Config { get; set; } = new();

    /// <summary>
    /// Result of a shutdown test.
    /// </summary>
    public ShutdownResult? LastResult { get; private set; }

    /// <summary>
    /// Tests shutdown behavior with a specified work producer.
    /// </summary>
    /// <param name="pipeline">The pipeline to shut down</param>
    /// <param name="workProducer">Async function that produces work during the test</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Shutdown result with timing and statistics</returns>
    public async Task<ShutdownResult> TestShutdownAsync(
        IShutdownable pipeline,
        Func<CancellationToken, Task> workProducer,
        CancellationToken cancellationToken = default)
    {
        var startTime = DateTime.UtcNow;
        _shutdownStopwatch.Restart();

        // Start producing work
        var workTask = workProducer(cancellationToken);

        // Give work a moment to start
        await Task.Delay(100, cancellationToken);

        // Initiate shutdown
        var shutdownTask = pipeline.StopAsync(cancellationToken);

        // Wait for shutdown with timeout
        var completedTask = await Task.WhenAny(
            shutdownTask,
            Task.Delay(Config.ShutdownTimeout, cancellationToken));

        _shutdownStopwatch.Stop();

        var result = new ShutdownResult
        {
            StartTime = startTime,
            ShutdownInitiated = true,
            ShutdownCompleted = completedTask == shutdownTask,
            ShutdownDurationMs = _shutdownStopwatch.ElapsedMilliseconds,
            TimedOut = completedTask != shutdownTask
        };

        if (!result.ShutdownCompleted)
        {
            result.Error = $"Shutdown did not complete within {Config.ShutdownTimeout.TotalMilliseconds}ms";
        }

        LastResult = result;
        return result;
    }

    /// <summary>
    /// Tests shutdown with no active work.
    /// </summary>
    /// <param name="pipeline">The pipeline to shut down</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Shutdown result</returns>
    public async Task<ShutdownResult> TestShutdownWithNoWorkAsync(
        IShutdownable pipeline,
        CancellationToken cancellationToken = default)
    {
        var startTime = DateTime.UtcNow;
        _shutdownStopwatch.Restart();

        await pipeline.StopAsync(cancellationToken);

        _shutdownStopwatch.Stop();

        var result = new ShutdownResult
        {
            StartTime = startTime,
            ShutdownInitiated = true,
            ShutdownCompleted = true,
            ShutdownDurationMs = _shutdownStopwatch.ElapsedMilliseconds,
            TimedOut = false,
            CompletedImmediately = _shutdownStopwatch.ElapsedMilliseconds <= 100
        };

        LastResult = result;
        return result;
    }

    /// <summary>
    /// Tests shutdown with active work that should complete.
    /// </summary>
    /// <param name="pipeline">The pipeline to shut down</param>
    /// <param name="workTask">Task representing ongoing work</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Shutdown result</returns>
    public async Task<ShutdownResult> TestShutdownWithActiveWorkAsync(
        IShutdownable pipeline,
        Task workTask,
        CancellationToken cancellationToken = default)
    {
        var startTime = DateTime.UtcNow;
        _shutdownStopwatch.Restart();

        // Wait a moment for work to be in-flight
        await Task.Delay(50, cancellationToken);

        // Initiate shutdown
        var shutdownTask = pipeline.StopAsync(cancellationToken);

        // Wait for both work and shutdown to complete
        var completedTask = await Task.WhenAny(
            Task.WhenAll(workTask, shutdownTask),
            Task.Delay(Config.ShutdownTimeout, cancellationToken));

        _shutdownStopwatch.Stop();

        var workCompleted = workTask.IsCompleted;
        var shutdownCompleted = shutdownTask.IsCompleted;

        var result = new ShutdownResult
        {
            StartTime = startTime,
            ShutdownInitiated = true,
            ShutdownCompleted = shutdownCompleted,
            WorkCompleted = workCompleted,
            ShutdownDurationMs = _shutdownStopwatch.ElapsedMilliseconds,
            TimedOut = !shutdownCompleted || !workCompleted
        };

        if (result.TimedOut)
        {
            result.Error = $"Shutdown or work did not complete within timeout. Work completed: {workCompleted}, Shutdown completed: {shutdownCompleted}";
        }

        LastResult = result;
        return result;
    }

    /// <summary>
    /// Validates that shutdown completed within expected time.
    /// </summary>
    /// <param name="result">The shutdown result to validate</param>
    /// <param name="maxDurationMs">Maximum acceptable duration in milliseconds</param>
    /// <returns>True if shutdown was successful and within time limit</returns>
    public static bool ValidateShutdownDuration(ShutdownResult result, long maxDurationMs = 5000)
    {
        return result.ShutdownCompleted &&
               !result.TimedOut &&
               result.ShutdownDurationMs <= maxDurationMs;
    }

    /// <summary>
    /// Validates that in-flight work completed during shutdown.
    /// </summary>
    /// <param name="result">The shutdown result to validate</param>
    /// <returns>True if work completed</returns>
    public static bool ValidateWorkCompleted(ShutdownResult result)
    {
        return result.WorkCompleted ?? true;
    }
}

/// <summary>
/// Interface for components that can be shut down gracefully.
/// </summary>
public interface IShutdownable
{
    Task StopAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Configuration for shutdown testing.
/// </summary>
public class ShutdownConfiguration
{
    /// <summary>
    /// Maximum time to wait for shutdown.
    /// </summary>
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// When true, new work should be rejected during shutdown.
    /// </summary>
    public bool RejectNewWork { get; set; } = true;
}

/// <summary>
/// Result of a shutdown test.
/// </summary>
public class ShutdownResult
{
    /// <summary>
    /// When the shutdown test started.
    /// </summary>
    public DateTime StartTime { get; set; }

    /// <summary>
    /// Whether shutdown was initiated.
    /// </summary>
    public bool ShutdownInitiated { get; set; }

    /// <summary>
    /// Whether shutdown completed successfully.
    /// </summary>
    public bool ShutdownCompleted { get; set; }

    /// <summary>
    /// Whether active work completed during shutdown.
    /// </summary>
    public bool? WorkCompleted { get; set; }

    /// <summary>
    /// Whether shutdown completed immediately (no work waiting).
    /// </summary>
    public bool? CompletedImmediately { get; set; }

    /// <summary>
    /// Duration of shutdown in milliseconds.
    /// </summary>
    public long ShutdownDurationMs { get; set; }

    /// <summary>
    /// Whether the shutdown timed out.
    /// </summary>
    public bool TimedOut { get; set; }

    /// <summary>
    /// Error message if shutdown failed.
    /// </summary>
    public string? Error { get; set; }

    /// <summary>
    /// Whether the shutdown was successful.
    /// </summary>
    public bool IsSuccessful => ShutdownCompleted && !TimedOut && string.IsNullOrEmpty(Error);

    /// <summary>
    /// Returns a formatted summary of the shutdown result.
    /// </summary>
    public string GetSummary()
    {
        var status = IsSuccessful ? "SUCCESS" : "FAILED";
        var workStatus = WorkCompleted.HasValue
            ? $"Work completed: {WorkCompleted}, "
            : "";
        return $"[{status}] Shutdown in {ShutdownDurationMs}ms ({workStatus}Timed out: {TimedOut})";
    }
}
