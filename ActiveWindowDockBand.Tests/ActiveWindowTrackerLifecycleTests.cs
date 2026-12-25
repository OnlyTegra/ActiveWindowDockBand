using ActiveWindowDockBand.Core;

namespace ActiveWindowDockBand.Tests;

public sealed class ActiveWindowTrackerLifecycleTests
{
    [Fact]
    public void CurrentWindow_BeforeStart_IsEmpty()
    {
        using var tracker = new ActiveWindowTracker();

        Assert.Equal(ActiveWindowInfo.Empty, tracker.CurrentWindow);
    }

    [Fact]
    public void StartAndStop_ShutsDownCleanly()
    {
        using var tracker = new ActiveWindowTracker();

        tracker.Start();
        Assert.NotNull(tracker.CurrentWindow);

        tracker.Stop();
        Assert.NotNull(tracker.CurrentWindow);
    }

    [Fact]
    public void Start_CalledMultipleTimes_IsIdempotent()
    {
        using var tracker = new ActiveWindowTracker();

        tracker.Start();
        tracker.Start();
        tracker.Start();

        Assert.NotNull(tracker.CurrentWindow);
        tracker.Stop();
    }

    [Fact]
    public void Stop_CalledWithoutStartOrMultipleTimes_IsIdempotent()
    {
        using var tracker = new ActiveWindowTracker();

        tracker.Stop();
        tracker.Stop();

        tracker.Start();
        tracker.Stop();
        tracker.Stop();
    }

    [Fact]
    public void Dispose_CalledMultipleTimes_IsIdempotent()
    {
        var tracker = new ActiveWindowTracker();

        tracker.Start();
        tracker.Dispose();
        tracker.Dispose();
        tracker.Dispose();
    }

    [Fact]
    public void Start_AfterDispose_ThrowsObjectDisposedException()
    {
        var tracker = new ActiveWindowTracker();
        tracker.Dispose();

        Assert.Throws<ObjectDisposedException>(() => tracker.Start());
    }

    [Fact]
    public void ShouldIgnoreProcess_CanBeUpdatedBeforeAndAfterStart()
    {
        Func<string, bool> initial = static name => string.Equals(name, "CmdPal", StringComparison.OrdinalIgnoreCase);
        Func<string, bool> updated = static _ => false;

        using var tracker = new ActiveWindowTracker(initial);
        Assert.Same(initial, tracker.ShouldIgnoreProcess);

        tracker.ShouldIgnoreProcess = updated;
        Assert.Same(updated, tracker.ShouldIgnoreProcess);

        tracker.Start();
        tracker.ShouldIgnoreProcess = null;
        Assert.Null(tracker.ShouldIgnoreProcess);

        tracker.ShouldIgnoreProcess = initial;
        Assert.Same(initial, tracker.ShouldIgnoreProcess);
        Assert.NotNull(tracker.CurrentWindow);

        tracker.Stop();
    }
}
