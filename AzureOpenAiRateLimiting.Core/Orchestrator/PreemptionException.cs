namespace AzureOpenAiRateLimiting.Core.Orchestrator;

/// <summary>
/// Exception thrown when a Standard or Background job is preempted by an Urgent job.
/// The job may be retried later or converted to a Background job.
/// </summary>
public class PreemptionException : Exception
{
    /// <summary>
    /// Creates a new PreemptionException with the default message.
    /// </summary>
    public PreemptionException()
        : base("Job was preempted by an Urgent priority job") { }

    /// <summary>
    /// Creates a new PreemptionException with a custom message.
    /// </summary>
    public PreemptionException(string message)
        : base(message) { }

    /// <summary>
    /// Creates a new PreemptionException with a custom message and inner exception.
    /// </summary>
    public PreemptionException(string message, Exception innerException)
        : base(message, innerException) { }
}
