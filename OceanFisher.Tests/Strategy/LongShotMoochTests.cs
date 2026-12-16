using OceanFisher.Core.Pure;
using Xunit;
using Xunit.Abstractions;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// 16:00 voyage of 2026-12-16, stop 1 (Southern Strait of Merlthor, night) in its current: Coral Manta missing, its
/// intuition needs two Great Grandmarlin mooched from Hi-aetherlouse. Mooch II went on the first Hi-aetherlouse; at
/// 16:03:24 (81 s of current left, Mooch II recharging, 3 Angler's Art, 1032 GP) the long-shot chase kept casting
/// Ragworm, and the two average-sized Hi-aetherlouse it caught couldn't be mooched.
/// </summary>
public class LongShotMoochTests
{
    private readonly ITestOutputHelper output;
    public LongShotMoochTests(ITestOutputHelper output) => this.output = output;

    private static Snap Strait(float left)
    {
        var s = new Snap { Main = 239, Spectral = 240, Time = TimeOfDay.Night, ZoneLeft = 300, Gp = 1032, MaxGp = 1032,
            CurrentBait = Kit.Ragworm, Stacks = 3, MoochIIReady = false, Last = Kit.Id("Aetheric Seadragon") }.Spectralize(left);
        s.MissingOnly("Coral Manta");
        return s.With(2613, 10);   // Coral Manta's own bait
    }

    [Fact]
    public void A_long_shot_chase_makes_the_fish_to_mooch_large_when_nothing_else_can_mooch_it()
    {
        var a = Kit.Engine().NextAction(Strait(81).Build());
        output.WriteLine($"{a.GetType().Name}: {a.Why}");
        output.WriteLine(Kit.Engine().Describe(Strait(81).Build()));
        Assert.True(a is UseFishingAction { ActionId: 26806 } && a.Why.Contains("to be mooched"), a.Why);   // Prize Catch
    }

    [Fact]
    public void Not_when_the_mooch_can_no_longer_follow_in_the_current()
    {
        var a = Kit.Engine().NextAction(Strait(12).Build());
        output.WriteLine($"{a.GetType().Name}: {a.Why}");
        Assert.False(a is UseFishingAction { ActionId: 26806 } && a.Why.Contains("mooched"), a.Why);
    }
}
