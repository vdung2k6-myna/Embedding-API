using System.Diagnostics;
using AzureOpenAiRateLimiting.Core.Telemetry;

namespace AzureOpenAiRateLimiting.Core.Orchestrator;

/// <summary>
/// Manages preemption signals between Urgent and Standard/Background jobs.
/// When Urgent jobs are active, Standard/Background jobs are preempted.
/// Thread-safe singleton implementation.
/// </summary>
public sealed class PreemptionManager : IDisposable
{
    private int _activeUrgentJobs;
    private CancellationTokenSource _preemptCts = new();
    private bool _disposed;

    /// <summary>
    /// Gets a token that is cancelled when preemption is active.
    /// Standard and Background jobs should check this token at batch boundaries.
    /// </summary>
    public CancellationToken PreemptionToken => _preemptCts.Token;

    /// <summary>
    /// Gets a value indicating whether preemption is currently active.
    /// True when one or more Urgent jobs are running.
    /// </summary>
    public bool IsPreemptionActive => _activeUrgentJobs > 0;

    /// <summary>
    /// Gets the number of currently active Urgent jobs.
    /// </summary>
    public int ActiveUrgentJobCount => Interlocked.CompareExchange(ref _activeUrgentJobs, 0, 0);

    /// <summary>
    /// Reserves capacity for an Urgent job.
    /// When the first Urgent job arrives, preemption becomes active.
    /// Returns an IDisposable that releases capacity when disposed.
    /// </summary>
    public IDisposable ReserveUrgentCapacity()
    {
        var newCount = Interlocked.Increment(ref _activeUrgentJobs);
        if (newCount == 1)
        {
            // First Urgent job - signal preemption
            _preemptCts.Cancel();

            // Emit preemption activated event
            using var activity = AzureOpenAiRateLimiting.Core.Telemetry.Telemetry.Preemption.StartActivity("Preemption.Activate");
            activity?.AddPreemptionEvent("preemption.activated", newCount);
        }
        return new Reservation(this);
    }

    /// <summary>
    /// Releases capacity after an Urgent job completes.
    /// When the last Urgent job completes, preemption is reset.
    /// </summary>
    public void ReleaseUrgentCapacity()
    {
        var newCount = Interlocked.Decrement(ref _activeUrgentJobs);
        if (newCount == 0)
        {
            // Last Urgent job - reset preemption signal
            var oldCts = Interlocked.Exchange(ref _preemptCts, new CancellationTokenSource());
            oldCts.Dispose();

            // Emit preemption deactivated event
            using var activity = AzureOpenAiRateLimiting.Core.Telemetry.Telemetry.Preemption.StartActivity("Preemption.Deactivate");
            activity?.AddPreemptionEvent("preemption.deactivated", newCount);
        }
    }

    /// <summary>
    /// Disposes the preemption manager and its cancellation token source.
    /// </summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _preemptCts.Dispose();
        }
    }

    /// <summary>
    /// Disposable reservation that releases capacity on dispose.
    /// </summary>
    private sealed class Reservation : IDisposable
    {
        private readonly PreemptionManager _manager;
        private bool _disposed;

        public Reservation(PreemptionManager manager)
        {
            _manager = manager;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _manager.ReleaseUrgentCapacity();
            }
        }
    }
}
