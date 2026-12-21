using System;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests;

public class AutoRetainerWaitTests
{
    private static readonly DateTime T0 = new(2026, 12, 20, 17, 53, 7);
    private const long Plenty = 900;

    [Theory]
    [InlineData("Waiting for AutoRetainer (retainers ready)")]
    [InlineData("Waiting for AutoRetainer (deployables ready)")]
    [InlineData("Waiting for AutoRetainer (retainers and deployables ready)")]
    [InlineData("Paused: Waiting for AutoRetainer (retainers ready)")]
    [InlineData("  waiting  for autoretainer  ")]
    [InlineData("Waiting for Auto Retainer")]
    [InlineData("AutoRetainer is handling the retainers")]
    public void Automators_hold_for_AutoRetainer_is_recognised(string status) =>
        Assert.True(AutoRetainerHold.Matches("Paused", status));

    [Theory]
    [InlineData("Paused", "Paused")]
    [InlineData("Paused", "")]
    [InlineData("Paused", null)]
    [InlineData("Paused", "AutoRetainer")]
    [InlineData("Paused", "Waiting for the market board")]
    [InlineData("Running", "Waiting for AutoRetainer")]
    [InlineData("Running", "Waiting for AutoRetainer to finish what it's doing")]
    [InlineData("Pausing", "Pausing: closing windows")]
    [InlineData("Idle", "Idle")]
    [InlineData(null, "Waiting for AutoRetainer (retainers ready)")]
    public void Other_statuses_are_not(string? state, string? status) =>
        Assert.False(AutoRetainerHold.Matches(state, status));

    [Fact]
    public void Nothing_to_wait_for_goes_on() =>
        Assert.Equal(AutoRetainerStep.Clear, new AutoRetainerWait().Check(T0, false, false, false, Plenty));

    [Theory]
    [InlineData(true, false, false, 3)]
    [InlineData(false, true, false, 3)]
    [InlineData(true, true, false, 3)]
    [InlineData(false, false, true, 8)]
    [InlineData(true, true, true, 8)]
    public void Each_wait_has_a_limit_and_is_given_up_once(bool busy, bool multi, bool held, int minutes)
    {
        var w = new AutoRetainerWait();
        Assert.Equal(AutoRetainerStep.Started, w.Check(T0, busy, multi, held, Plenty));
        Assert.Equal(AutoRetainerStep.Waiting, w.Check(T0.AddMinutes(minutes).AddSeconds(-1), busy, multi, held, Plenty));
        Assert.Equal(AutoRetainerStep.GiveUp, w.Check(T0.AddMinutes(minutes), busy, multi, held, Plenty));
        // Multi mode left on for good: never waited for again on this voyage.
        Assert.Equal(AutoRetainerStep.Clear, w.Check(T0.AddMinutes(minutes).AddSeconds(1), busy, multi, held, Plenty));
        Assert.True(w.GivenUp);
    }

    [Fact]
    public void The_boarding_deadline_ends_any_wait()
    {
        var w = new AutoRetainerWait();
        Assert.Equal(AutoRetainerStep.Started, w.Check(T0, false, false, true, 120));
        Assert.Equal(AutoRetainerStep.GiveUp, w.Check(T0.AddSeconds(60), false, false, true, AutoRetainerWait.DeadlineMarginSeconds));
    }

    [Fact]
    public void A_gap_starts_the_wait_over_and_reset_forgets_it()
    {
        var w = new AutoRetainerWait();
        w.Check(T0, false, false, true, Plenty);
        Assert.Equal(AutoRetainerStep.Clear, w.Check(T0.AddMinutes(1), false, false, false, Plenty));
        Assert.Equal(AutoRetainerStep.Started, w.Check(T0.AddMinutes(4), true, false, false, Plenty));
        Assert.Equal(AutoRetainerStep.GiveUp, w.Check(T0.AddMinutes(7), true, false, false, Plenty));
        w.Reset();
        Assert.False(w.GivenUp);
        Assert.Equal(AutoRetainerStep.Started, w.Check(T0.AddMinutes(8), true, false, false, Plenty));
    }

    [Fact]
    public void The_longer_limit_stays_once_Automator_held_in_this_wait()
    {
        var w = new AutoRetainerWait();
        w.Check(T0, true, false, true, Plenty);
        Assert.Equal(AutoRetainerStep.Waiting, w.Check(T0.AddMinutes(5), true, false, false, Plenty));
    }
}
