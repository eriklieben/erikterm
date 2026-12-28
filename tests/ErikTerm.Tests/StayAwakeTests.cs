using ErikTerm.App.Host;
using ErikTerm.App.Native;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>stay_awake: when the computer is kept from sleeping (Host/StayAwake.cs), and the system's block itself (Native/SleepBlock.cs).</summary>
public class StayAwakeTests
{
    private sealed class FakeBlock : ISleepBlock
    {
        public bool Held { get; private set; }
        public bool Refuses { get; init; }
        public int Asked { get; private set; }
        public bool Take() { Asked++; return Held = !Refuses; }
        public void Release() => Held = false;
    }

    private const long Hour = 3_600_000;

    private static void Tick(StayAwake sut, long now, bool working, StayAwakeMode mode = StayAwakeMode.PluggedIn, bool battery = false) =>
        sut.Tick(now, mode, () => [new AgentAtWork(working, 0, now)], () => battery);

    [Test]
    public async Task It_is_held_during_a_turn_and_a_minute_after()
    {
        // Arrange
        var block = new FakeBlock();
        var sut = new StayAwake(block);

        // Act
        Tick(sut, 10_000, working: true);
        bool during = block.Held;
        Tick(sut, 60_000, working: false);
        bool justAfter = block.Held;
        Tick(sut, 71_000, working: false);

        // Assert
        await Assert.That(during).IsTrue();
        await Assert.That(justAfter).IsTrue();
        await Assert.That(block.Held).IsFalse();
        await Assert.That(block.Asked).IsEqualTo(1);
    }

    [Test]
    [Arguments(StayAwakeMode.PluggedIn, false, true)]
    [Arguments(StayAwakeMode.PluggedIn, true, false)]
    [Arguments(StayAwakeMode.Always, true, true)]
    [Arguments(StayAwakeMode.Off, false, false)]
    public async Task The_setting_and_the_battery_decide(StayAwakeMode mode, bool battery, bool held)
    {
        // Arrange
        var block = new FakeBlock();
        var sut = new StayAwake(block);

        // Act
        Tick(sut, 10_000, working: true, mode, battery);

        // Assert
        await Assert.That(block.Held).IsEqualTo(held);
    }

    [Test]
    public async Task Unplugging_ends_it_at_once()
    {
        // Arrange
        var block = new FakeBlock();
        var sut = new StayAwake(block);
        Tick(sut, 10_000, working: true);

        // Act
        Tick(sut, 20_000, working: true, battery: true);

        // Assert
        await Assert.That(block.Held).IsFalse();
    }

    [Test]
    public async Task A_refusal_is_not_asked_about_again_right_away()
    {
        // Arrange
        var block = new FakeBlock { Refuses = true };
        var sut = new StayAwake(block);

        // Act
        for (long now = 0; now < StayAwake.RetryMs + 10_000; now += 5000) Tick(sut, now, working: true);

        // Assert
        await Assert.That(block.Asked).IsEqualTo(2);
    }

    [Test]
    [Arguments(true, 0L, Hour, true)] // printing
    [Arguments(false, 0L, Hour, false)] // idle, or waiting for an answer
    [Arguments(true, 0L, Hour - StayAwake.SilentMs, false)] // silent for half an hour
    [Arguments(true, Hour - 1000, 0L, true)] // just started, nothing printed yet
    public async Task An_agent_counts_while_it_works_and_is_not_stuck(bool working, long since, long lastOutput, bool counts)
    {
        // Act
        bool result = StayAwake.Counts(new AgentAtWork(working, since, lastOutput), Hour);

        // Assert
        await Assert.That(result).IsEqualTo(counts);
    }

    [Test]
    public async Task A_turn_of_eight_hours_no_longer_counts()
    {
        // Act
        bool result = StayAwake.Counts(new AgentAtWork(true, 0, 8 * Hour), 8 * Hour);

        // Assert
        await Assert.That(result).IsFalse();
    }

    [Test]
    [Arguments("", StayAwakeMode.PluggedIn, 0)]
    [Arguments("stay_awake = \"always\"", StayAwakeMode.Always, 0)]
    [Arguments("stay_awake = \"off\"", StayAwakeMode.Off, 0)]
    [Arguments("stay_awake = \"maybe\"", StayAwakeMode.PluggedIn, 1)]
    public async Task The_setting_is_read_from_the_config(string toml, StayAwakeMode expected, int warnings)
    {
        // Act
        var result = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(result.Settings.StayAwake).IsEqualTo(expected);
        await Assert.That(result.Diagnostics.Count).IsEqualTo(warnings);
    }

    [Test]
    public async Task On_linux_only_sleep_is_blocked_and_the_tool_ends_with_its_pipe()
    {
        // Act
        string[] command = SleepBlock.Command(macOS: false);

        // Assert
        await Assert.That(command).Contains("--what=sleep").And.Contains("cat");
        await Assert.That(SleepBlock.Command(macOS: true)[1]).IsEqualTo("-i");
    }
}
