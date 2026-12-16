using System;
using System.Collections.Generic;
using System.Linq;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// The mission look-ahead (0.1.56): a mission catch is worth its share of the bonus times the chance the rest of the
/// voyage can finish the mission, with no cap. Bloodbrine Sea is the 14:00 voyage of 2026-12-15 (crabs 4/13).
/// </summary>
public class MissionLookAheadTests
{
    private static readonly StopInfo Strait = new(1, 3, 243, 244, TimeOfDay.Sunset, "Northern Strait of Merlthor");
    private static readonly StopInfo Bloodbrine = new(2, 6, 248, 249, TimeOfDay.Night, "Open Bloodbrine Sea");

    private static MissionPlanner Planner()
    {
        var av = new Availability(Kit.Db);
        return new MissionPlanner(Kit.Db, av, new BaitEvaluator(Kit.Db, av, new StrategySettings()));
    }

    private static Mission Crabs(int progress, int target = 13, uint id = 1) =>
        new(id, "Catch crabs", MissionKind.Category, Tug.Unknown, 0, new uint[] { 21 }, target, progress);

    private static Mission Done(uint id) => new(id, "done", MissionKind.MinStars, Tug.Unknown, 3, Array.Empty<uint>(), 5, 5);

    /// <summary>The last stop of the Bloodbrine voyage (night, its current over) with these missions.</summary>
    private static FishingSnapshot LastStop(float left, params Mission[] missions)
    {
        var s = new Snap { Main = 248, Spectral = 249, Time = TimeOfDay.Night, ZoneLeft = left, SpectralDone = true };
        s.Missions.AddRange(missions);
        return s.Build();
    }

    private static FishingSnapshot StraitStop(float left, bool withLater, params Mission[] missions)
    {
        var s = new Snap { Main = 243, Spectral = 244, Time = TimeOfDay.Sunset, ZoneLeft = left, SpectralDone = true };
        s.Missions.AddRange(missions);
        return s.Build() with { LaterStops = withLater ? new[] { Bloodbrine } : Array.Empty<StopInfo>() };
    }

    private static double Chance(FishingSnapshot s) => Planner().Outlook(s).Values.Single();

    [Fact]
    public void The_chance_is_that_of_catching_enough_when_so_many_are_expected()
    {
        Assert.Equal(0, MissionPlanner.Chance(0, 3));
        Assert.Equal(0, MissionPlanner.Chance(5, 0));
        Assert.InRange(MissionPlanner.Chance(9, 9), 0.5, 0.6);      // about a half when equal
        Assert.InRange(MissionPlanner.Chance(3, 9), 0, 0.01);
        Assert.InRange(MissionPlanner.Chance(30, 9), 0.999, 1);
        Assert.True(MissionPlanner.Chance(12, 9) > MissionPlanner.Chance(10, 9));
        Assert.Equal(1 - Math.Exp(-2), MissionPlanner.Chance(2, 1), 9);
    }

    [Fact]
    public void A_mission_the_last_stop_cannot_supply_counts_little_and_one_it_can_counts_fully()
    {
        // 14:00 on 2026-12-15: 9 crabs still needed at the last stop, about 7 to be had there.
        Assert.InRange(Chance(LastStop(300, Crabs(4))), 0.05, 0.5);
        Assert.InRange(Chance(LastStop(300, Crabs(11))), 0.9, 1);
        Assert.True(Chance(LastStop(60, Crabs(4))) < 0.01);
    }

    [Fact]
    public void Later_stops_count_towards_a_mission()
    {
        var alone = Chance(StraitStop(60, false, Crabs(7)));
        var withLater = Chance(StraitStop(60, true, Crabs(7)));
        Assert.True(withLater > alone + 0.3, $"{alone:0.00} -> {withLater:0.00}");
    }

    [Fact]
    public void Missions_are_not_capped_and_are_weighed_by_the_chance()
    {
        var crab = Kit.Db.Fish(Kit.Id("Thaliak Crab"))!;   // 9 points
        var missions = new[] { Crabs(11), Done(2), Done(3) };   // the third mission: x1.1 -> x1.2
        EvalContext Ctx(double? chance) =>
            new(248, TimeOfDay.Night, null, false, false, Goal.Points, false, false, missions, _ => true,
                MissionChances: chance is { } c ? new Dictionary<uint, double> { [1] = c } : null);
        var full = BonusPlanner.CatchBonus(Kit.Db, Ctx(1), crab, 1);
        Assert.Equal(0.1 * BonusPlanner.DefaultVoyageScore / 2, full, 6);   // 600: far over the old 1.5 x 9 + 20 cap
        Assert.Equal(full / 4, BonusPlanner.CatchBonus(Kit.Db, Ctx(0.25), crab, 1), 6);
        Assert.Equal(0, BonusPlanner.CatchBonus(Kit.Db, Ctx(0), crab, 1));
        Assert.Equal(full, BonusPlanner.CatchBonus(Kit.Db, Ctx(null), crab, 1), 6);   // no look-ahead: reachable
    }

    [Fact]
    public void The_engine_goes_for_a_mission_it_can_finish_and_not_for_one_it_cannot()
    {
        // The third mission needs 2 crabs at the last stop: Ragworm (Thaliak Crab bites in 3 to 7 s).
        var engine = Kit.Engine();
        Assert.NotEqual(Kit.Ragworm, BaitOf(Kit.Engine().NextAction(LastStop(300))));   // with no mission: something else
        Assert.Equal(Kit.Ragworm, BaitOf(engine.NextAction(LastStop(300, Crabs(11), Done(2), Done(3)))));
        Assert.Contains("Catch crabs: 2 more", engine.MissionOutlookText(LastStop(300, Crabs(11), Done(2), Done(3))));
        // 9 crabs with a minute left can't be done: the bait is the one it takes with no mission at all.
        var none = BaitOf(Kit.Engine().NextAction(LastStop(60)));
        Assert.Equal(none, BaitOf(Kit.Engine().NextAction(LastStop(60, Crabs(4), Done(2), Done(3)))));
    }

    private static Snap GinkgoChase(params Mission[] missions)
    {
        // Outer Rothlyt Sound by day, Ginkgo Fin's intuition (3 Rothlyt Kelp) up, Ragworm cast under Chum.
        var s = new Snap
        {
            Main = 250, Spectral = 251, Time = TimeOfDay.Day, Weather = 4, ZoneLeft = 300, SpectralDone = true,
            Intuition = true, IntuitionLeft = 40, EarnedBy = new() { [Kit.Id("Rothlyt Kelp")] = 3 },
            CurrentBait = Kit.Ragworm, ChumActive = true,
        };
        s.Missions.AddRange(missions);
        return s;
    }

    private static Mission Fugu(int progress) =>
        new(1, "Catch fugu", MissionKind.Category, Tug.Unknown, 0, new uint[] { 20 }, 13, progress);

    [Fact]
    public void A_fish_the_last_mission_needs_is_kept_during_an_intuition_it_cannot_be_for()
    {
        // 08:00 voyage of 2026-12-16: Crow Puffer (fugu, ! at 3-6 s) let go 4 times while Ginkgo Fin (!!!) was chased,
        // with the third mission 7 fugu short.
        var with = Kit.Engine().OnBite(GinkgoChase(Fugu(6), Done(2), Done(3)).Build(), Tug.Weak, 4f, Kit.Ragworm);
        Assert.Equal(HookKind.Hook, with.Kind);
        Assert.Contains("can't be Ginkgo Fin but is worth", with.Why);
        // No mission for it (or one already done): let go as before.
        Assert.Equal(HookKind.LetGo, Kit.Engine().OnBite(GinkgoChase().Build(), Tug.Weak, 4f, Kit.Ragworm).Kind);
        Assert.Equal(HookKind.LetGo, Kit.Engine().OnBite(GinkgoChase(Fugu(13), Done(2), Done(3)).Build(), Tug.Weak, 4f, Kit.Ragworm).Kind);
        // A fish no mission wants is still let go with the mission open (Living Lantern, !!).
        Assert.Equal(HookKind.LetGo, Kit.Engine().OnBite(GinkgoChase(Fugu(6), Done(2), Done(3)).Build(), Tug.Strong, 9f, Kit.Ragworm).Kind);
    }

    private static uint BaitOf(FishingAction a) => a switch
    {
        ChangeBait c => c.BaitId,
        Cast => 0,
        _ => throw new InvalidOperationException(a.ToString()),
    };
}
