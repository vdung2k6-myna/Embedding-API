using AzureOpenAiRateLimiting.Core.Orchestrator;
using System.Collections.Concurrent;

namespace AzureOpenAiRateLimiting.Core.Tests.Unit;

/// <summary>
/// Tests for PreemptionManager (Task 1.7).
/// Verifies thread-safe preemption coordination between Urgent and Standard jobs.
/// </summary>
public class PreemptionManagerTests : IDisposable
{
    private readonly List<PreemptionManager> _managers = new();

    private PreemptionManager CreateManager()
    {
        var manager = new PreemptionManager();
        _managers.Add(manager);
        return manager;
    }

    [Fact]
    public void Constructor_InitialState_IsNotPreempting()
    {
        // Arrange
        var manager = CreateManager();

        // Assert
        Assert.False(manager.IsPreemptionActive);
        Assert.Equal(0, manager.ActiveUrgentJobCount);
        Assert.False(manager.PreemptionToken.IsCancellationRequested);
    }

    [Fact]
    public void ReserveUrgentCapacity_FirstJob_SetsPreemptionActive()
    {
        // Arrange
        var manager = CreateManager();

        // Act
        var reservation = manager.ReserveUrgentCapacity();

        // Assert
        Assert.True(manager.IsPreemptionActive);
        Assert.Equal(1, manager.ActiveUrgentJobCount);
        Assert.True(manager.PreemptionToken.IsCancellationRequested);

        reservation.Dispose();
    }

    [Fact]
    public void ReserveUrgentCapacity_MultipleJobs_KeepsPreemptionActive()
    {
        // Arrange
        var manager = CreateManager();

        // Act
        var res1 = manager.ReserveUrgentCapacity();
        var res2 = manager.ReserveUrgentCapacity();
        var res3 = manager.ReserveUrgentCapacity();

        // Assert
        Assert.True(manager.IsPreemptionActive);
        Assert.Equal(3, manager.ActiveUrgentJobCount);
        Assert.True(manager.PreemptionToken.IsCancellationRequested);

        res1.Dispose();
        res2.Dispose();
        res3.Dispose();
    }

    [Fact]
    public void ReleaseUrgentCapacity_LastJob_ClearsPreemption()
    {
        // Arrange
        var manager = CreateManager();
        var res = manager.ReserveUrgentCapacity();

        // Act
        res.Dispose();

        // Assert
        Assert.False(manager.IsPreemptionActive);
        Assert.Equal(0, manager.ActiveUrgentJobCount);
        Assert.False(manager.PreemptionToken.IsCancellationRequested);
    }

    [Fact]
    public void ReleaseUrgentCapacity_NotLastJob_KeepsPreemptionActive()
    {
        // Arrange
        var manager = CreateManager();
        var res1 = manager.ReserveUrgentCapacity();
        var res2 = manager.ReserveUrgentCapacity();

        // Act
        res1.Dispose();

        // Assert
        Assert.True(manager.IsPreemptionActive);
        Assert.Equal(1, manager.ActiveUrgentJobCount);
        Assert.True(manager.PreemptionToken.IsCancellationRequested);

        res2.Dispose();
    }

    [Fact]
    public void PreemptionToken_Cancelled_ThrowsOnCheck()
    {
        // Arrange
        var manager = CreateManager();
        var res = manager.ReserveUrgentCapacity();

        // Act & Assert
        Assert.True(manager.PreemptionToken.IsCancellationRequested);
        Assert.Throws<OperationCanceledException>(() =>
            manager.PreemptionToken.ThrowIfCancellationRequested());

        res.Dispose();
    }

    [Fact]
    public async Task ConcurrentReservations_MaintainsCorrectCount()
    {
        // Arrange
        var manager = CreateManager();
        var reservations = new ConcurrentBag<IDisposable>();
        var tasks = new List<Task>();

        // Act - Create 100 concurrent reservations
        for (int i = 0; i < 100; i++)
        {
            tasks.Add(Task.Run(() => reservations.Add(manager.ReserveUrgentCapacity()), TestContext.Current.CancellationToken));
        }

        await Task.WhenAll(tasks);

        // Assert
        Assert.Equal(100, manager.ActiveUrgentJobCount);
        Assert.True(manager.IsPreemptionActive);

        // Cleanup
        foreach (var res in reservations)
        {
            res.Dispose();
        }

        Assert.Equal(0, manager.ActiveUrgentJobCount);
        Assert.False(manager.IsPreemptionActive);
    }

    [Fact]
    public void Reservation_Disposable_ReleasesOnDispose()
    {
        // Arrange
        var manager = CreateManager();

        // Act - Use using statement for RAII pattern
        using (manager.ReserveUrgentCapacity())
        {
            Assert.True(manager.IsPreemptionActive);
        }

        // Assert - After dispose, preemption is cleared
        Assert.False(manager.IsPreemptionActive);
    }

    [Fact]
    public void MultipleDisposeCalls_DoNotThrow()
    {
        // Arrange
        var manager = CreateManager();
        var res = manager.ReserveUrgentCapacity();

        // Act
        res.Dispose();

        // Assert - Second dispose should be safe (no-op)
        var exception = Record.Exception(() => res.Dispose());
        Assert.Null(exception);
    }

    public void Dispose()
    {
        foreach (var manager in _managers)
        {
            manager.Dispose();
        }
    }
}
