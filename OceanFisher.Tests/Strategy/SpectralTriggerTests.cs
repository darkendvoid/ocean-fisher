using System.Linq;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// Points before the stop's spectral current: fish for the zone's "Spectral" fish (its catch may start the current),
/// hold green intuition chases until the current has come; missing fish still come first. Prize Catch for points.
/// </summary>
public class SpectralTriggerTests
{
    private const uint PrizeCatch = 26806;

    // Galadion Bay (237) at sunset, Fair Skies: Spectral Megalodon bites (not in Clear Skies), best on Krill.
    private static Snap Galadion() => new() { Weather = 2, CurrentBait = Kit.Plump, ZoneLeft = 420 };

    private static FishingAction Settle(StrategyEngine e, Snap s)
    {
        var a = e.NextAction(s.Build());
        if (a is ChangeBait cb) { s.CurrentBait = cb.BaitId; a = e.NextAction(s.Build()); }
        return a;
    }

    [Fact]
    public void Before_the_current_the_bait_is_the_one_for_the_fish_that_may_start_it()
    {
        var a = Settle(Kit.Engine(), Galadion());
        Assert.IsType<Cast>(a);
        Assert.Contains("Spectral Megalodon may start it", a.Why);
    }

    [Fact]
    public void A_points_chase_waits_until_the_current_has_come_or_cannot()
    {
        // Window open: no Drunkfish chase.
        Assert.DoesNotContain("Chasing", Settle(Kit.Engine(), Galadion()).Why);
        // The current has come and gone: the chase is on.
        var done = Galadion();
        done.SpectralDone = true;
        Assert.Contains("Chasing fish Drunkfish", Settle(Kit.Engine(), done).Why);
        // Clear Skies: the trigger fish can't bite, so there is nothing to wait for.
        var clear = Galadion();
        clear.Weather = 1;
        Assert.Contains("Chasing fish Drunkfish", Settle(Kit.Engine(), clear).Why);
        // Setting off: as before.
        Assert.Contains("Chasing fish Drunkfish",
            Settle(Kit.Engine(new StrategySettings { FishForSpectralCurrent = false }), Galadion()).Why);
        // Under 1:30 (and the catch's landing) left: no current can start any more, and no trigger bait.
        var late = Galadion();
        late.ZoneLeft = 100;
        Assert.DoesNotContain("spectral current", Settle(Kit.Engine(), late).Why);
    }

    [Fact]
    public void Every_normal_zone_has_one_trigger_fish()
    {
        var zones = Kit.Db.AllFish.Where(f => !f.Spectral).GroupBy(f => f.FishingSpotId).ToArray();
        Assert.NotEmpty(zones);
        foreach (var z in zones)
            Assert.True(z.Count(SpectralTrigger.IsTrigger) == 1,
                $"spot {z.Key}: {string.Join(", ", z.Where(SpectralTrigger.IsTrigger).Select(f => f.Name))}");
    }

    [Fact]
    public void Outer_Rothlyt_Sound_fishes_for_Spectresaur_before_the_current()
    {
        // The 04:00 voyage of 2026-12-14 chased Ginkgo Fin from the start of the stop: Spectresaur wasn't taken for
        // the trigger fish (not named "Spectral").
        var s = new Snap { Main = 250, Spectral = 251, Time = TimeOfDay.Night, Weather = 2, CurrentBait = Kit.Ragworm, ZoneLeft = 420 };
        var a = Settle(Kit.Engine(), s);
        Assert.IsType<Cast>(a);
        Assert.Contains("Spectresaur may start it", a.Why);
        Assert.DoesNotContain("Ginkgo Fin", a.Why);
    }

    [Fact]
    public void Missing_fish_come_before_the_current()
    {
        var s = Galadion();
        s.Goal = Goal.MissingFish;   // nothing logged
        var why = Settle(Kit.Engine(), s).Why;
        Assert.Contains("Chasing missing fish", why);
        Assert.DoesNotContain("spectral current", why);
    }

    [Fact]
    public void Prize_catch_for_points_with_gp_to_spare()
    {
        var e = Kit.Engine();
        // Normal water, too late for a chase or the current: GP full, the Triple Hook reserve still kept.
        var normal = new Snap { Weather = 2, CurrentBait = Kit.Plump, ZoneLeft = 85, Gp = 1000, MaxGp = 1000 };
        var a = Settle(e, normal);
        Assert.Equal(PrizeCatch, Assert.IsType<UseFishingAction>(a).ActionId);
        Assert.Contains("worth double", a.Why);
        normal.Gp = 900;
        Assert.False(e.NextAction(normal.Build()) is UseFishingAction { ActionId: PrizeCatch });
        normal.Gp = 1000;
        normal.PrizeActive = true;   // already up: not again (Chum may follow while GP is still full)
        Assert.False(e.NextAction(normal.Build()) is UseFishingAction { ActionId: PrizeCatch });
        normal.PrizeActive = false;
        normal.Goal = Goal.Leveling;
        Assert.False(Settle(e, normal) is UseFishingAction { ActionId: PrizeCatch });

        // Spectral current: while 700 GP stay for a Triple Hook.
        var current = new Snap { CurrentBait = Kit.Plump, Gp = 900, MaxGp = 1000 }.Spectralize(100);
        Assert.Equal(PrizeCatch, Assert.IsType<UseFishingAction>(Settle(e, current)).ActionId);
        current.Gp = 850;
        Assert.False(Settle(e, current) is UseFishingAction { ActionId: PrizeCatch });
        Assert.False(Settle(Kit.Engine(new StrategySettings { UsePrizeCatch = false }), current) is UseFishingAction { ActionId: PrizeCatch });

        // An Identical Cast's cast: Prize Catch first when its Triple Hook stays affordable.
        var ic = new Snap { CurrentBait = Kit.Plump, Gp = 900, MaxGp = 1000, Last = Kit.Id("Funnel Shark"), IdenticalActive = true }
            .Spectralize(100);
        Assert.Equal(PrizeCatch, Assert.IsType<UseFishingAction>(e.NextAction(ic.Build())).ActionId);
        ic.Gp = 800;
        Assert.IsType<Cast>(e.NextAction(ic.Build()));
    }
}
