using OceanFisher.Core.Pure;
using Xunit;
using Xunit.Abstractions;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// 10:00 voyage of 2026-12-19, stop 1 (Southern Strait of Merlthor, night) before its current: Coral Manta, missing,
/// bites only in the current, and the casts went to La Noscean Jelly (Ragworm) for points. Spectral Discus, which may
/// start the current, bites Krill more often (3.3% of its pool against 2.1%).
/// </summary>
public class MissingInCurrentTests
{
    private readonly ITestOutputHelper output;
    public MissingInCurrentTests(ITestOutputHelper output) => this.output = output;

    private static Snap Strait() =>
        new Snap { Main = 239, Spectral = 240, Time = TimeOfDay.Night, Weather = 2, ZoneLeft = 400, Gp = 1032, MaxGp = 1032,
            CurrentBait = Kit.Ragworm }.MissingOnly("Coral Manta");

    [Fact]
    public void A_missing_fish_in_the_current_sends_the_casts_after_the_fish_that_starts_it()
    {
        var a = Kit.Engine().NextAction(Strait().With(2613, 10).Build());   // Coral Manta's own bait in the bag
        output.WriteLine($"{a.GetType().Name}: {a.Why}");
        Assert.True(a is ChangeBait { BaitId: Kit.Krill }, a.Why);
        Assert.Contains("Coral Manta", a.Why);
    }

    [Fact]
    public void Not_when_the_bag_lacks_what_the_missing_fish_takes()
    {
        var a = Kit.Engine().NextAction(Strait().Build());
        output.WriteLine($"{a.GetType().Name}: {a.Why}");
        Assert.DoesNotContain("Coral Manta", a.Why);
    }
}
