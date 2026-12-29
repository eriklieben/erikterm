using ErikTerm.App.Host;
using ErikTerm.App.SystemPreferences;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>When the first window gets the system's accessibility preferences (Host/AccessibilityWatcher.cs).</summary>
public class AccessibilityWatcherTests
{
    [Test]
    public async Task The_first_window_waits_for_a_slow_read_that_started_earlier()
    {
        // Arrange: the answer comes only after the window asked for it
        var system = new SlowPreferences(new SystemAccessibility { ReduceMotion = true });
        var owner = new Owner();
        var watcher = new AccessibilityWatcher(owner, system);
        watcher.StartRead();
        var answer = Task.Run(async () => { await Task.Delay(20); system.Answer.Set(); });

        // Act
        watcher.ApplyFirst();
        var settings = watcher.Apply(new Settings { AnimationDurationMs = 200 });
        await answer;

        // Assert
        await Assert.That(owner.Changes).IsEqualTo(1);
        await Assert.That(watcher.Effective.ReduceMotion).IsTrue();
        await Assert.That(settings.AnimationDurationMs).IsEqualTo(0);
    }

    [Test]
    public async Task Later_windows_do_not_read_or_wait_again()
    {
        // Arrange
        var system = new SlowPreferences(new SystemAccessibility { ReduceMotion = true });
        system.Answer.Set();
        var owner = new Owner { LoopRunning = true };
        var watcher = new AccessibilityWatcher(owner, system);
        watcher.StartRead();
        await owner.Woken.Task.WaitAsync(TimeSpan.FromSeconds(30)); // the read is in: on a busy machine it can take longer than the window waits
        watcher.ApplyFirst();

        // Act
        watcher.ApplyFirst();

        // Assert
        await Assert.That(system.Reads).IsEqualTo(1);
        await Assert.That(owner.Changes).IsEqualTo(1);
    }

    private sealed class SlowPreferences(SystemAccessibility result) : IAccessibilityPreferences
    {
        public ManualResetEventSlim Answer { get; } = new();
        public int Reads;
        public bool ReadsSlowly => true;

        public SystemAccessibility Read()
        {
            Interlocked.Increment(ref Reads);
            Answer.Wait(10_000);
            return result;
        }
    }

    private sealed class Owner : IAccessibilityOwner
    {
        public int Changes;
        public TaskCompletionSource Woken { get; } = new();
        public void Wake() => Woken.TrySetResult();
        public bool LoopRunning { get; init; }
        public bool IsWayland => true;
        public void SystemAccessibilityChanged() => Changes++;
    }
}
