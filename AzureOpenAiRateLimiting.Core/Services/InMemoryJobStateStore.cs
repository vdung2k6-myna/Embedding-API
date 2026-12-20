using System.Collections.Concurrent;
using AzureOpenAiRateLimiting.Core.Models;
using AzureOpenAiRateLimiting.Core.Orchestrator;
using Microsoft.Extensions.Logging;

namespace AzureOpenAiRateLimiting.Core.Services;

/// <summary>
/// In-memory implementation of IJobStateStore for development and testing.
/// Data is lost on application restart - use SqlServerJobStateStore for production.
/// </summary>
public class InMemoryJobStateStore : IJobStateStore
{
    private readonly ConcurrentDictionary<string, BackgroundJobState> _states = new();
    private readonly ConcurrentDictionary<string, IReadOnlyList<EmbeddedChunk>> _results = new();
    private readonly ILogger<InMemoryJobStateStore> _logger;

    public InMemoryJobStateStore(ILogger<InMemoryJobStateStore> logger)
    {
        _logger = logger;
    }

    public Task<string> CreateAsync(
        IReadOnlyList<DocumentChunk> chunks,
        CancellationToken cancellationToken = default)
    {
        var jobId = Guid.NewGuid().ToString();

        var state = new BackgroundJobState
        {
            JobId = jobId,
            TotalChunks = chunks.Count,
            PendingChunks = chunks.ToList(),
            State = JobState.Pending,
            CreatedAt = DateTime.UtcNow
        };

        _states[jobId] = state;

        _logger.LogInformation(
            "Created background job {JobId} with {Count} chunks",
            jobId, chunks.Count);

        return Task.FromResult(jobId);
    }

    public Task SaveAsync(
        BackgroundJobState state,
        CancellationToken cancellationToken = default)
    {
        _states[state.JobId] = state;
        return Task.CompletedTask;
    }

    public Task<BackgroundJobState?> GetAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        _states.TryGetValue(jobId, out var state);
        return Task.FromResult(state);
    }

    public Task MarkCompleteAsync(
        string jobId,
        IReadOnlyList<EmbeddedChunk> results,
        CancellationToken cancellationToken = default)
    {
        if (_states.TryGetValue(jobId, out var state))
        {
            state.State = JobState.Completed;
            state.CompletedAt = DateTime.UtcNow;
            state.CompletedChunks = state.TotalChunks;
            state.PendingChunks = new List<DocumentChunk>();

            _results[jobId] = results;

            _logger.LogInformation(
                "Marked background job {JobId} as complete with {Count} results",
                jobId, results.Count);
        }

        return Task.CompletedTask;
    }

    public Task<JobStatusInfo?> GetStatusAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        if (!_states.TryGetValue(jobId, out var state))
        {
            return Task.FromResult<JobStatusInfo?>(null);
        }

        var status = new JobStatusInfo
        {
            JobId = state.JobId,
            State = state.State,
            TotalChunks = state.TotalChunks,
            CompletedChunks = state.CompletedChunks,
            CreatedAt = state.CreatedAt,
            StartedAt = state.StartedAt,
            EstimatedCompletionAt = CalculateEstimatedCompletion(state)
        };

        return Task.FromResult<JobStatusInfo?>(status);
    }

    public Task<IReadOnlyList<EmbeddedChunk>?> GetResultsAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        _results.TryGetValue(jobId, out var results);
        return Task.FromResult(results);
    }

    public Task<int> CleanupOldJobsAsync(
        TimeSpan olderThan,
        CancellationToken cancellationToken = default)
    {
        var cutoff = DateTime.UtcNow.Subtract(olderThan);
        var toRemove = _states
            .Where(s => s.Value.State == JobState.Completed && s.Value.CompletedAt < cutoff)
            .Select(s => s.Key)
            .ToList();

        foreach (var jobId in toRemove)
        {
            _states.TryRemove(jobId, out _);
            _results.TryRemove(jobId, out _);
        }

        _logger.LogInformation(
            "Cleaned up {Count} old background jobs",
            toRemove.Count);

        return Task.FromResult(toRemove.Count);
    }

    private DateTime? CalculateEstimatedCompletion(BackgroundJobState state)
    {
        if (state.State == JobState.Completed)
            return state.CompletedAt;

        if (state.State != JobState.Running || state.StartedAt == null)
            return null;

        var elapsed = DateTime.UtcNow - state.StartedAt.Value;
        var remainingChunks = state.TotalChunks - state.CompletedChunks;

        if (state.CompletedChunks <= 0)
            return null;

        var rate = elapsed.TotalSeconds / state.CompletedChunks;
        var estimatedSeconds = rate * remainingChunks;

        return DateTime.UtcNow.AddSeconds(estimatedSeconds);
    }
}
