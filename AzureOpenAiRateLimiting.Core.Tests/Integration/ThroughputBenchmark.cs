using System.Diagnostics;

namespace AzureOpenAiRateLimiting.Core.Tests.Integration;

/// <summary>
/// Utility for measuring pipeline throughput and comparing against baselines.
/// Used for integration testing to verify performance meets or exceeds previous implementation.
/// </summary>
public class ThroughputBenchmark
{
    private readonly List<BenchmarkResult> _results = new();

    /// <summary>
    /// Measures the time taken to execute an operation and calculates throughput.
    /// </summary>
    /// <param name="operation">The async operation to measure</param>
    /// <param name="itemCount">Number of items being processed</param>
    /// <param name="iterationName">Name of this iteration for reporting</param>
    /// <returns>Benchmark result with timing and throughput statistics</returns>
    public async Task<BenchmarkResult> MeasureAsync(
        Func<Task> operation,
        int itemCount,
        string iterationName = "")
    {
        // Force garbage collection before measurement for more consistent results
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var stopwatch = Stopwatch.StartNew();
        var startTime = DateTime.UtcNow;

        try
        {
            await operation();
        }
        finally
        {
            stopwatch.Stop();
        }

        var result = new BenchmarkResult
        {
            IterationName = iterationName,
            ItemCount = itemCount,
            DurationMs = stopwatch.ElapsedMilliseconds,
            StartTime = startTime,
            EndTime = DateTime.UtcNow,
            Throughput = itemCount / stopwatch.Elapsed.TotalSeconds
        };

        _results.Add(result);
        return result;
    }

    /// <summary>
    /// Runs multiple iterations and returns the average throughput.
    /// </summary>
    /// <param name="operation">The async operation to measure</param>
    /// <param name="itemCount">Number of items being processed per iteration</param>
    /// <param name="iterations">Number of iterations to run</param>
    /// <returns>Average benchmark result across all iterations</returns>
    public async Task<BenchmarkResult> MeasureAverageAsync(
        Func<Task> operation,
        int itemCount,
        int iterations = 3)
    {
        _results.Clear();

        for (int i = 0; i < iterations; i++)
        {
            await MeasureAsync(operation, itemCount, $"Iteration {i + 1}/{iterations}");
        }

        return new BenchmarkResult
        {
            IterationName = "Average",
            ItemCount = itemCount,
            DurationMs = (long)_results.Average(r => r.DurationMs),
            Throughput = _results.Average(r => r.Throughput),
            StartTime = _results.First().StartTime,
            EndTime = _results.Last().EndTime
        };
    }

    /// <summary>
    /// Compares measured throughput against a baseline.
    /// </summary>
    /// <param name="measured">The measured throughput</param>
    /// <param name="baseline">The baseline throughput to compare against</param>
    /// <param name="threshold">Minimum acceptable ratio (e.g., 0.9 for 90%)</param>
    /// <returns>True if measured throughput meets or exceeds the threshold</returns>
    public static bool MeetsBaseline(double measured, double baseline, double threshold = 0.9)
    {
        var ratio = measured / baseline;
        return ratio >= threshold;
    }

    /// <summary>
    /// Gets all results from this benchmark session.
    /// </summary>
    public IReadOnlyList<BenchmarkResult> GetAllResults()
    {
        return _results.AsReadOnly();
    }

    /// <summary>
    /// Clears all recorded results.
    /// </summary>
    public void Clear()
    {
        _results.Clear();
    }
}

/// <summary>
/// Result of a benchmark measurement.
/// </summary>
public class BenchmarkResult
{
    /// <summary>
    /// Name identifying this iteration.
    /// </summary>
    public string IterationName { get; set; } = "";

    /// <summary>
    /// Number of items processed.
    /// </summary>
    public int ItemCount { get; set; }

    /// <summary>
    /// Duration in milliseconds.
    /// </summary>
    public long DurationMs { get; set; }

    /// <summary>
    /// Throughput in operations per second.
    /// </summary>
    public double Throughput { get; set; }

    /// <summary>
    /// Start time of the measurement.
    /// </summary>
    public DateTime StartTime { get; set; }

    /// <summary>
    /// End time of the measurement.
    /// </summary>
    public DateTime EndTime { get; set; }

    /// <summary>
    /// Returns a formatted summary of the benchmark result.
    /// </summary>
    public string GetSummary()
    {
        return $"{IterationName}: {ItemCount} items in {DurationMs}ms ({Throughput:F2} ops/sec)";
    }
}

/// <summary>
/// Configuration for throughput benchmarks.
/// </summary>
public class BenchmarkConfiguration
{
    /// <summary>
    /// Baseline throughput in operations per second.
    /// Default is 50 ops/sec based on historical performance.
    /// </summary>
    public double BaselineThroughput { get; set; } = 50.0;

    /// <summary>
    /// Minimum acceptable ratio of measured/baseline (e.g., 0.9 = 90%).
    /// </summary>
    public double ThresholdRatio { get; set; } = 0.9;

    /// <summary>
    /// Number of iterations to run for averaging.
    /// </summary>
    public int Iterations { get; set; } = 3;

    /// <summary>
    /// Number of items to process per iteration.
    /// </summary>
    public int ItemsPerIteration { get; set; } = 100;

    /// <summary>
    /// Validates that the measured throughput meets the baseline threshold.
    /// </summary>
    /// <param name="measuredThroughput">The measured throughput</param>
    /// <returns>True if the measured throughput meets or exceeds the threshold</returns>
    public bool ValidateThroughput(double measuredThroughput)
    {
        return ThroughputBenchmark.MeetsBaseline(measuredThroughput, BaselineThroughput, ThresholdRatio);
    }
}
