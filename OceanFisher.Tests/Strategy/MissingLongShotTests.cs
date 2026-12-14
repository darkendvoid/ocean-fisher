using System.Linq;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>Missing mode goes for a missing intuition fish while it has a fair chance, even when its usual time doesn't fit.</summary>
public class MissingLongShotTests
{
    private static Snap UnnamedMargin(float left, bool logEverythingElse = true)
    {
        var snap = new Snap { Goal = Goal.MissingFish, Main = 334, Spectral = 335, Time = TimeOfDay.Day, ZoneLeft = left, SpectralDone = true };
        var frolicsome = Kit.Id("Frolicsome Fish");
        if (logEverythingElse)
            foreach (var f in Kit.Db.FishAt(334).Concat(Kit.Db.FishAt(335)))
                if (f.ItemId != frolicsome) snap.Logged.Add(f.ItemId);
        return snap;
    }

    [Fact]
    public void A_missing_intuition_fish_is_chased_while_it_may_still_land()
    {
        // Stop 1 of the 02:00 voyage of 2026-12-14: 218 s left, Frolicsome Fish (3 Rhotano Dahlia, about 338 s) missing,
        // and it fished for points instead.
        var why = Kit.Engine().NextAction(UnnamedMargin(218).Build()).Why;
        Assert.Contains("Frolicsome Fish", why);
        Assert.Contains("the intuition comes in the time left", why);
    }

    [Fact]
    public void Too_little_time_for_any_real_chance_fishes_for_points()
    {
        Assert.DoesNotContain("Frolicsome Fish", Kit.Engine().NextAction(UnnamedMargin(60).Build()).Why);
    }

    [Theory]
    [InlineData(280, 3, 60, 218, 0.15, 0.35)]   // three catches of ~93 s each and a 60 s try in 218 s
    [InlineData(0, 0, 60, 218, 1, 1)]           // nothing left to catch
    [InlineData(280, 3, 60, 50, 0, 0)]          // no room for the try
    public void Chance_in_time(double seconds, int catches, double trySeconds, double budget, double lo, double hi) =>
        Assert.InRange(TargetPlanner.ChanceInTime(seconds, catches, trySeconds, budget), lo, hi);
}

/// <summary>The odds of an intuition's try, from our logs rather than a guess.</summary>
public class IntuitionOddsTests
{
    [Fact]
    public void A_green_fish_bites_in_about_a_third_of_its_intuitions()
    {
        // Sabaton was planned at "94% it bites in one intuition" (00:00, 04:00 and 08:00 voyages of 2026-12-14); none
        // of its 3 intuitions landed it, and about 13 of the 53 intuitions in our logs landed their fish.
        var snap = new Snap { Main = 241, Spectral = 242, Time = TimeOfDay.Night, ZoneLeft = 420, SpectralDone = true }
            .MissingOnly("Sabaton");
        var why = Kit.Engine().NextAction(snap.Build()).Why;
        var m = System.Text.RegularExpressions.Regex.Match(why, @"(\d+)% it bites in one intuition");
        Assert.True(m.Success, why);
        Assert.InRange(int.Parse(m.Groups[1].Value), 20, 45);
    }
}
