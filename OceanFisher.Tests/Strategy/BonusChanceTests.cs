using System;
using System.Collections.Generic;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// 08:00 voyage of 2026-12-21: three Triple Hooks went on 70-79 point, three-at-a-time fish for the 35 spectral catches
/// bonus, on a voyage that ended with 49. A count bonus is worth what a catch adds to the chance of reaching it.
/// </summary>
public class BonusChanceTests
{
    private static readonly FishInfo Fish = Kit.Db.Fish(Kit.Id("Heavenskey"))!;

    private static double Spectral(int caught, float left, int laterStops, int yield = 3, Goal goal = Goal.Points, bool guard = false)
    {
        var p = new VoyageProgress(3000, new Dictionary<uint, int>(), caught, true, true) { StopsAfterThis = laterStops };
        var c = new EvalContext(238, TimeOfDay.Day, null, true, false, goal, true, true, Array.Empty<Mission>(), _ => true,
            p, left, GpGuard: guard);
        return BonusPlanner.CatchBonus(Kit.Db, c, Fish, yield);
    }

    [Fact]
    public void A_bonus_all_but_sure_is_worth_about_nothing()
    {
        // 30 caught, two stops to come: 35 is nearly certain (and 15 is already done).
        Assert.True(Spectral(30, 100, 2) < 10, $"{Spectral(30, 100, 2)}");
        Assert.True(BonusPlanner.SpectralReachChance(5, 12, 2) > 0.95);
    }

    [Fact]
    public void A_bonus_out_of_reach_is_worth_about_nothing()
    {
        Assert.True(Spectral(2, 10, 0) < 1, $"{Spectral(2, 10, 0)}");
    }

    [Fact]
    public void A_bonus_on_the_edge_is_worth_a_lot()
    {
        // The last stop's current with 8 s left and two catches still needed: three fish make it.
        var edge = Spectral(33, 8, 0);
        Assert.Equal(1.5 * 3 * Fish.Points + 60, edge, 6);   // at the cap
        Assert.True(edge > 10 * Spectral(30, 100, 2));
    }

    [Fact]
    public void Later_currents_may_not_come()
    {
        // 15 needed, none left now: the two later stops have to bring a current.
        var both = BonusPlanner.SpectralReachChance(15, 0, 2);
        Assert.InRange(both, 0.3, 0.6);
        Assert.Equal(0, BonusPlanner.SpectralReachChance(15, 0, 0), 6);
        Assert.Equal(1, BonusPlanner.SpectralReachChance(0, 0, 0));
    }

    [Fact]
    public void Leveling_and_a_guarded_context_keep_the_even_share()
    {
        // Two stops to come and 10 needed: 3 fish of the 10 were worth 0.2 x 12000 x 3/10, capped.
        var cap = 1.5 * 3 * Fish.Points + 60;
        Assert.Equal(cap, Spectral(25, 100, 2, goal: Goal.Leveling), 6);
        Assert.Equal(cap, Spectral(25, 100, 2, guard: true), 6);
    }
}
