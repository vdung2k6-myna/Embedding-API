using AzureOpenAiRateLimiting.Core.RateLimiting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;

namespace AzureOpenAiRateLimiting.Core.Orchestrator;

/// <summary>
/// Health check for the embedding system that reports status of all components.
/// </summary>
public class OrchestratorHealthCheck : IHealthCheck
{
    private readonly IAsyncPolicy _circuitBreaker;
    private readonly EmbeddingRateLimiter _rateLimiter;
    private readonly ILogger<OrchestratorHealthCheck> _logger;

    public OrchestratorHealthCheck(
        IAsyncPolicy circuitBreaker,
        EmbeddingRateLimiter rateLimiter,
        ILogger<OrchestratorHealthCheck> logger)
    {
        _circuitBreaker = circuitBreaker;
        _rateLimiter = rateLimiter;
        _logger = logger;
    }

    /// <summary>
    /// Checks the health of the embedding orchestrator and all its components.
    /// </summary>
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var data = new Dictionary<string, object>();
            var statuses = new List<string>();
            var isHealthy = true;

            // 1. Circuit Breaker Status
            var circuitState = GetCircuitBreakerState();
            data["circuitState"] = circuitState;

            if (circuitState == "Open")
            {
                statuses.Add("Circuit breaker is OPEN - Azure OpenAI may be experiencing issues");
                isHealthy = false;
            }

            // 2. Rate Limiter Status
            var (tpmUtilization, rpmUtilization) = _rateLimiter.GetUtilization();
            data["tpmUtilization"] = $"{tpmUtilization:F1}%";
            data["rpmUtilization"] = $"{rpmUtilization:F1}%";
            data["tpmAvailable"] = (int)_rateLimiter.GetAvailableTokens();
            data["rpmAvailable"] = (int)_rateLimiter.GetAvailableRequests();

            if (tpmUtilization > 90 || rpmUtilization > 90)
            {
                statuses.Add($"High rate limit utilization: TPM {tpmUtilization:F1}%, RPM {rpmUtilization:F1}%");
            }

            // Build status message
            var description = isHealthy
                ? "Orchestrator is healthy"
                : string.Join("; ", statuses);

            var result = isHealthy
                ? HealthCheckResult.Healthy(description, data)
                : HealthCheckResult.Degraded(description, data: data);

            return Task.FromResult(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Health check failed");
            return Task.FromResult(HealthCheckResult.Unhealthy("Health check failed", ex));
        }
    }

    /// <summary>
    /// Gets detailed health information including all metrics.
    /// </summary>
    public Task<OrchestratorHealthStatus> GetDetailedStatusAsync(CancellationToken cancellationToken = default)
    {
        var (tpmUtilization, rpmUtilization) = _rateLimiter.GetUtilization();

        var status = new OrchestratorHealthStatus
        {
            CircuitState = GetCircuitBreakerState(),
            TpmUtilization = tpmUtilization,
            RpmUtilization = rpmUtilization,
            TpmAvailable = (int)_rateLimiter.GetAvailableTokens(),
            RpmAvailable = (int)_rateLimiter.GetAvailableRequests(),
            Timestamp = DateTime.UtcNow
        };

        return Task.FromResult(status);
    }

    /// <summary>
    /// Gets the current circuit breaker state as a string.
    /// </summary>
    private string GetCircuitBreakerState()
    {
        // Try to cast to circuit breaker policy to get state
        if (_circuitBreaker is AsyncCircuitBreakerPolicy cbPolicy)
        {
            return cbPolicy.CircuitState.ToString();
        }
        return "Unknown";
    }
}

/// <summary>
/// Detailed health status for the orchestrator.
/// </summary>
public class OrchestratorHealthStatus
{
    public string CircuitState { get; set; } = "Unknown";
    public double TpmUtilization { get; set; }
    public double RpmUtilization { get; set; }
    public int TpmAvailable { get; set; }
    public int RpmAvailable { get; set; }
    public DateTime Timestamp { get; set; }
}
