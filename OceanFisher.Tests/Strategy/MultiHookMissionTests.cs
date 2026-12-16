using System;
using OceanFisher.Core.Pure;
using Xunit;
using Xunit.Abstractions;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// The last stop of the 10:00 voyage of 2026-12-16 (Open Rhotano Sea, day, its current over): the weak-bite mission
/// was 29/34 with about 85 s left and 1024 GP, and Lampfish and Rhotano Sardine were each landed with a plain Hook.
/// A Double or Triple Hook on them would have finished it: the multi hooks counted the fish's points only, and Triple
/// Hook was kept for spectral currents.
/// </summary>
public class MultiHookMissionTests
{
    private readonly ITestOutputHelper output;
    public MultiHookMissionTests(ITestOutputHelper output) => this.output = output;

    private static readonly StopInfo Later = new(2, 6, 248, 249, TimeOfDay.Night, "Open Bloodbrine Sea");

    private static Mission Weak(int progress) => new(3, "Catch fish with a weak bite (!)", MissionKind.Tug, Tug.Weak, 0, Array.Empty<uint>(), 34, progress);
    private static Mission Done(uint id) => new(id, "done", MissionKind.MinStars, Tug.Unknown, 3, Array.Empty<uint>(), 5, 5);

    private static Snap Rhotano(float left, int gp, params Mission[] missions)
    {
        var s = new Snap { Main = 241, Spectral = 242, Time = TimeOfDay.Day, ZoneLeft = left, SpectralDone = true, Gp = gp, MaxGp = 1032, CurrentBait = Kit.Ragworm };
        s.Missions.AddRange(missions);
        return s;
    }

    private HookDecision Bite(FishingSnapshot s, float t)
    {
        var d = Kit.Engine().OnBite(s, Tug.Weak, t, Kit.Ragworm);
        output.WriteLine($"{d.Kind}: {d.Why}");
        return d;
    }

    [Fact]
    public void The_last_weak_bites_of_the_voyage_are_triple_hooked_for_the_mission()
    {
        var s = Rhotano(85, 1000, Done(1), Done(2), Weak(29)).Build();
        Assert.Equal(HookKind.TripleHook, Bite(s, 15f).Kind);   // Lampfish
        Assert.Equal(HookKind.TripleHook, Bite(s, 9f).Kind);    // Rhotano Sardine
    }

    [Fact]
    public void A_mission_fish_is_worth_a_double_hook_even_when_its_points_are_not()
    {
        // A stop still to come: the GP is no longer spare, and a Triple Hook would leave the next stop short.
        var none = Rhotano(85, 1000).Build() with { LaterStops = new[] { Later } };
        Assert.Equal(HookKind.Hook, Bite(none, 15f).Kind);     // Lampfish 47 x 2 is under the 200 minimum
        var mission = Rhotano(85, 1000, Done(1), Done(2), Weak(29)).Build() with { LaterStops = new[] { Later } };
        var d = Bite(mission, 15f);
        Assert.Equal(HookKind.DoubleHook, d.Kind);
        Assert.Contains("missions", d.Why);
    }

    [Fact]
    public void Gp_left_at_the_end_of_the_voyage_goes_to_triple_hooks_but_not_before_a_current()
    {
        // No missions: the last stop's GP would be wasted, so even 47-point fish get it.
        Assert.Equal(HookKind.TripleHook, Bite(Rhotano(85, 1000).Build(), 15f).Kind);
        // The stop's current may still come: the GP is kept for it.
        var before = Rhotano(200, 1000);
        before.SpectralDone = false;
        Assert.NotEqual(HookKind.TripleHook, Bite(before.Build(), 15f).Kind);
    }

    [Fact]
    public void Landing_three_late_raises_the_chance_far_more_than_landing_one()
    {
        // 5 needed, about 3 to be had: one fish barely helps, three make it likely.
        var one = BonusPlanner.ChanceGain(3, 5, 1);
        var three = BonusPlanner.ChanceGain(3, 5, 3);
        Assert.True(three > 4 * one, $"{one} vs {three}");
        Assert.Equal(1 - MissionPlanner.Chance(2, 5), BonusPlanner.ChanceGain(3, 5, 5), 9);
    }

    /// <summary>
    /// The last stop of the 14:00 voyage of 2026-12-16 (Outer Rothlyt Sound, sunset, no current yet) at the first Crow
    /// Puffer bite (14:19:32, about 240 s left): fugu 7/13 as the third mission and 1032 GP. Every fugu was
    /// single-hooked and the mission ended one short.
    /// </summary>
    private static Snap Rothlyt(params Mission[] missions)
    {
        var s = new Snap { Main = 250, Spectral = 251, Time = TimeOfDay.Sunset, ZoneLeft = 240, Gp = 1032, MaxGp = 1032, CurrentBait = Kit.Ragworm };
        s.Missions.AddRange(missions);
        return s;
    }

    private static Mission Fugu(int progress) => new(4, "Catch fugu", MissionKind.Category, Tug.Unknown, 0, new uint[] { 20 }, 13, progress);

    [Fact]
    public void A_cordial_at_hand_lets_a_mission_double_hook_through_the_current_reserve()
    {
        var bare = Rothlyt(Done(1), Done(2), Fugu(7));
        Assert.Equal(HookKind.Hook, Bite(bare.Build(), 5f).Kind);   // 632 left, nothing to put it back
        var cordial = Rothlyt(Done(1), Done(2), Fugu(7)).With(6141, 5);
        output.WriteLine(Kit.Engine().MissionOutlookText(cordial.Build()));
        var d = Bite(cordial.Build(), 5f);
        Assert.Equal(HookKind.DoubleHook, d.Kind);
        // Without the mission, 10-point Crow Puffers still don't get the GP.
        Assert.Equal(HookKind.Hook, Bite(Rothlyt().With(6141, 5).Build(), 5f).Kind);
    }
}
