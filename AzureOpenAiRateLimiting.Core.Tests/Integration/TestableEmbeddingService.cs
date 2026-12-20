using Azure;
using Azure.AI.OpenAI;
using AzureOpenAiRateLimiting.Core.Models;
using AzureOpenAiRateLimiting.Core.Services;

namespace AzureOpenAiRateLimiting.Core.Tests.Integration;

/// <summary>
/// Testable implementation of IAzureOpenAiEmbeddingService that can simulate
/// various failure modes including transient errors, persistent failures, and latency.
/// Used for integration testing resilience and error handling.
/// </summary>
public class TestableEmbeddingService : IAzureOpenAiEmbeddingService
{
    private readonly Random _random = new();
    private readonly List<ServiceCall> _callHistory = new();
    private readonly object _historyLock = new();

    /// <summary>
    /// Configuration for failure injection behavior.
    /// </summary>
    public FailureConfiguration Config { get; set; } = new();

    /// <summary>
    /// History of all service calls made.
    /// </summary>
    public IReadOnlyList<ServiceCall> CallHistory
    {
        get
        {
            lock (_historyLock)
            {
                return _callHistory.ToList().AsReadOnly();
            }
        }
    }

    /// <summary>
    /// Clears the call history.
    /// </summary>
    public void ClearHistory()
    {
        lock (_historyLock)
        {
            _callHistory.Clear();
        }
    }

    public async Task<IReadOnlyList<EmbeddedChunk>> GenerateEmbeddingsAsync(
        IReadOnlyList<DocumentChunk> chunks,
        CancellationToken cancellationToken = default)
    {
        return await ExecuteWithBehaviorAsync(chunks, cancellationToken);
    }

    public async Task<IReadOnlyList<EmbeddedChunk>> GenerateEmbeddingsWithDeadlineAsync(
        IReadOnlyList<DocumentChunk> chunks,
        TimeSpan deadline,
        CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(deadline);

        try
        {
            return await ExecuteWithBehaviorAsync(chunks, cts.Token);
        }
        catch (OperationCanceledException) when (cts.Token.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Operation exceeded deadline of {deadline.TotalSeconds}s");
        }
    }

    private async Task<IReadOnlyList<EmbeddedChunk>> ExecuteWithBehaviorAsync(
        IReadOnlyList<DocumentChunk> chunks,
        CancellationToken cancellationToken)
    {
        var call = new ServiceCall
        {
            Timestamp = DateTime.UtcNow,
            ChunkCount = chunks.Count,
            TokenCount = chunks.Sum(c => c.TokenCount)
        };

        try
        {
            // Simulate configured latency
            if (Config.FixedLatencyMs > 0)
            {
                await Task.Delay(Config.FixedLatencyMs, cancellationToken);
            }
            else if (Config.VariableLatencyMs > 0)
            {
                var jitter = _random.Next(Config.VariableLatencyMs / 2);
                await Task.Delay(Config.FixedLatencyMs + jitter, cancellationToken);
            }

            // Check for simulated failures
            if (ShouldInjectFailure(out var exception))
            {
                call.Succeeded = false;
                call.Error = exception.Message;
                RecordCall(call);
                throw exception;
            }

            // Generate mock embeddings
            var result = chunks.Select(c => new EmbeddedChunk
            {
                Content = c.Content,
                SectionHeader = c.SectionHeader,
                ChunkIndex = c.ChunkIndex,
                PageNumbers = c.PageNumbers,
                TokenCount = c.TokenCount,
                Embedding = GenerateMockEmbedding(Config.EmbeddingDimensions)
            }).ToList();

            call.Succeeded = true;
            call.ResultCount = result.Count;
            RecordCall(call);

            return result;
        }
        catch (Exception ex) when (ex is not RequestFailedException && ex is not TimeoutException)
        {
            call.Succeeded = false;
            call.Error = ex.Message;
            RecordCall(call);
            throw;
        }
    }

    private bool ShouldInjectFailure(out Exception exception)
    {
        exception = null!;

        // Check for persistent failure mode
        if (Config.PersistentFailureMode)
        {
            exception = new RequestFailedException(500, "Persistent failure mode", "InternalError", null);
            return true;
        }

        // Check for transient failure (429)
        if (Config.TransientFailureRate > 0 && _random.NextDouble() < Config.TransientFailureRate)
        {
            var retryAfter = _random.Next(1, 5);
            exception = new RequestFailedException(
                429,
                "Rate limit exceeded. Please retry after {retryAfter} seconds.",
                "RateLimitExceeded",
                null);
            return true;
        }

        // Check for service unavailable (503)
        if (Config.ServiceUnavailableRate > 0 && _random.NextDouble() < Config.ServiceUnavailableRate)
        {
            exception = new RequestFailedException(503, "Service temporarily unavailable", "ServiceUnavailable", null);
            return true;
        }

        // Check for random exceptions
        if (Config.RandomExceptionRate > 0 && _random.NextDouble() < Config.RandomExceptionRate)
        {
            exception = new HttpRequestException("Network error occurred");
            return true;
        }

        return false;
    }

    private void RecordCall(ServiceCall call)
    {
        lock (_historyLock)
        {
            _callHistory.Add(call);
        }
    }

    private float[] GenerateMockEmbedding(int dimensions)
    {
        var embedding = new float[dimensions];
        var sum = 0.0;

        for (int i = 0; i < dimensions; i++)
        {
            var value = (float)(_random.NextDouble() * 2 - 1);
            embedding[i] = value;
            sum += value * value;
        }

        // Normalize
        var norm = (float)Math.Sqrt(sum);
        if (norm > 0)
        {
            for (int i = 0; i < dimensions; i++)
            {
                embedding[i] /= norm;
            }
        }

        return embedding;
    }

    /// <summary>
    /// Configuration for failure injection behavior.
    /// </summary>
    public class FailureConfiguration
    {
        /// <summary>
        /// Rate of transient failures (429) between 0.0 and 1.0.
        /// </summary>
        public double TransientFailureRate { get; set; } = 0;

        /// <summary>
        /// Rate of service unavailable failures (503) between 0.0 and 1.0.
        /// </summary>
        public double ServiceUnavailableRate { get; set; } = 0;

        /// <summary>
        /// Rate of random network exceptions between 0.0 and 1.0.
        /// </summary>
        public double RandomExceptionRate { get; set; } = 0;

        /// <summary>
        /// When true, all calls will fail with 500 errors.
        /// </summary>
        public bool PersistentFailureMode { get; set; } = false;

        /// <summary>
        /// Fixed latency in milliseconds for every call.
        /// </summary>
        public int FixedLatencyMs { get; set; } = 0;

        /// <summary>
        /// Additional variable latency (jitter) in milliseconds.
        /// </summary>
        public int VariableLatencyMs { get; set; } = 0;

        /// <summary>
        /// Dimensions for generated embeddings. Default is 3072 (text-embedding-3-large).
        /// </summary>
        public int EmbeddingDimensions { get; set; } = 3072;
    }

    /// <summary>
    /// Record of a service call.
    /// </summary>
    public class ServiceCall
    {
        public DateTime Timestamp { get; set; }
        public int ChunkCount { get; set; }
        public int TokenCount { get; set; }
        public bool Succeeded { get; set; }
        public int ResultCount { get; set; }
        public string? Error { get; set; }
        public TimeSpan Duration => DateTime.UtcNow - Timestamp;
    }
}
