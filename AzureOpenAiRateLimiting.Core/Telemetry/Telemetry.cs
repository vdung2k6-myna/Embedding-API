using System.Diagnostics;

namespace AzureOpenAiRateLimiting.Core.Telemetry;

/// <summary>
/// Static ActivitySource instances for manual OpenTelemetry instrumentation.
/// </summary>
public static class Telemetry
{
    /// <summary>
    /// ActivitySource for the Orchestrator component (job submission).
    /// </summary>
    public static readonly ActivitySource Orchestrator = new("Embedding.Orchestrator", "1.0.0");

    /// <summary>
    /// ActivitySource for the Pipeline component (execution, batch processing).
    /// </summary>
    public static readonly ActivitySource Pipeline = new("Embedding.Pipeline", "1.0.0");

    /// <summary>
    /// ActivitySource for the RateLimit component (rate limiting, wait times).
    /// </summary>
    public static readonly ActivitySource RateLimit = new("Embedding.RateLimit", "1.0.0");

    /// <summary>
    /// ActivitySource for the Preemption component (preemption events).
    /// </summary>
    public static readonly ActivitySource Preemption = new("Embedding.Preemption", "1.0.0");

    /// <summary>
    /// ActivitySource for the Background component (background job progress).
    /// </summary>
    public static readonly ActivitySource Background = new("Embedding.Background", "1.0.0");
}

/// <summary>
/// Extension methods for Activity to simplify common telemetry patterns.
/// </summary>
public static class ActivityExtensions
{
    /// <summary>
    /// Sets common job tags on an Activity.
    /// </summary>
    public static Activity SetJobTags(this Activity activity, string jobType, int chunkCount, string? jobId = null)
    {
        activity.SetTag("job.type", jobType);
        activity.SetTag("job.chunks", chunkCount);
        if (jobId != null)
        {
            activity.SetTag("job.id", jobId);
        }
        return activity;
    }

    /// <summary>
    /// Sets deadline information on an Activity.
    /// </summary>
    public static Activity SetDeadlineTags(this Activity activity, TimeSpan deadline)
    {
        activity.SetTag("job.deadline_ms", deadline.TotalMilliseconds);
        return activity;
    }

    /// <summary>
    /// Sets pipeline type information on an Activity.
    /// </summary>
    public static Activity SetPipelineType(this Activity activity, string pipelineType)
    {
        activity.SetTag("pipeline.type", pipelineType);
        return activity;
    }

    /// <summary>
    /// Sets batch information on an Activity.
    /// </summary>
    public static Activity SetBatchTags(this Activity activity, int batchSize, int batchIndex)
    {
        activity.SetTag("batch.size", batchSize);
        activity.SetTag("batch.index", batchIndex);
        return activity;
    }

    /// <summary>
    /// Sets rate limit information on an Activity.
    /// </summary>
    public static Activity SetRateLimitTags(this Activity activity, int tokensRequested, long remainingTokens, long remainingRequests)
    {
        activity.SetTag("rate_limit.tokens_requested", tokensRequested);
        activity.SetTag("rate_limit.remaining.tpm", remainingTokens);
        activity.SetTag("rate_limit.remaining.rpm", remainingRequests);
        return activity;
    }

    /// <summary>
    /// Adds a preemption event to the current Activity.
    /// </summary>
    public static void AddPreemptionEvent(this Activity activity, string eventName, int activeUrgentJobCount)
    {
        var tags = new ActivityTagsCollection
        {
            { "preemption.active_jobs", activeUrgentJobCount }
        };
        activity.AddEvent(new ActivityEvent(eventName, tags: tags));
    }

    /// <summary>
    /// Adds a rate limit update event to the current Activity.
    /// </summary>
    public static void AddRateLimitUpdateEvent(this Activity activity, long? remainingTokens, long? remainingRequests)
    {
        var tags = new ActivityTagsCollection();
        if (remainingTokens.HasValue)
        {
            tags.Add("rate_limit.remaining.tpm", remainingTokens.Value);
        }
        if (remainingRequests.HasValue)
        {
            tags.Add("rate_limit.remaining.rpm", remainingRequests.Value);
        }
        activity.AddEvent(new ActivityEvent("rate_limit.updated", tags: tags));
    }

    /// <summary>
    /// Adds a progress update event to the current Activity.
    /// </summary>
    public static void AddProgressEvent(this Activity activity, int completedChunks, int totalChunks)
    {
        var percentage = totalChunks > 0 ? (100 * completedChunks / totalChunks) : 0;
        var tags = new ActivityTagsCollection
        {
            { "progress.completed", completedChunks },
            { "progress.total", totalChunks },
            { "progress.percentage", percentage }
        };
        activity.AddEvent(new ActivityEvent("progress.update", tags: tags));
    }

    /// <summary>
    /// Sets the Activity status to Error with the given description.
    /// </summary>
    public static Activity SetErrorStatus(this Activity activity, string description)
    {
        activity.SetStatus(ActivityStatusCode.Error, description);
        return activity;
    }
}
