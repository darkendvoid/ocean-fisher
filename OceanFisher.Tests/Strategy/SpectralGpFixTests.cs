using System;
using System.Collections.Generic;
using OceanFisher.Core.Pure;
using Xunit;
using Xunit.Abstractions;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// The Triple Hook is for the fish that come six or seven at a time, justified by their own points (08:00 voyage of
/// 2026-12-21: it went on three-at-a-time fish for the spectral catch bonus, and Gugrusaurus got Double Hooks).
/// </summary>
public class SpectralGpFixTests
{
    private const uint PrizeCatch = 26806;
    private readonly ITestOutputHelper output;
    public SpectralGpFixTests(ITestOutputHelper output) => this.output = output;

    private static readonly StopInfo Northern = new(2, 3, 243, 244, TimeOfDay.Sunset, "Northern Strait");

    private static Snap Galadion(int gp, bool prize = false) =>
        new() { Time = TimeOfDay.Day, Gp = gp, MaxGp = 1032, CurrentBait = Kit.Ragworm, PrizeActive = prize };

    private HookDecision Bite(FishingSnapshot s, Tug tug, float t, uint bait)
    {
        var d = Kit.Engine().OnBite(s, tug, t, bait);
        output.WriteLine($"{d.Kind}: {d.Why}");
        return d;
    }

    private static FishingSnapshot Current(Snap snap, float left, int caught, params StopInfo[] later)
    {
        snap.Spectralize(left);
        snap.ZoneLeft = left + 150;
        return snap.Build() with
        {
            LaterStops = later,
            Progress = new VoyageProgress(2700, new Dictionary<uint, int>(), caught, true, false) { StopsAfterThis = later.Length },
        };
    }

    [Fact]
    public void Three_at_a_time_fish_are_not_triple_hooked_for_the_count_bonus_with_better_to_come()
    {
        // 08:10:06: Heavenskey under Prize Catch, 16 spectral catches, Ghost Shark and Merman's Mane in the current.
        var d = Bite(Current(Galadion(774, prize: true), 115, 16, Northern), Tug.Weak, 3f, Kit.Ragworm);
        Assert.NotEqual(HookKind.TripleHook, d.Kind);
    }

    [Fact]
    public void Seven_and_six_at_a_time_fish_are_triple_hooked_by_their_own_points()
    {
        // Ghost Shark bite (78 x 7 and others): under the 700 minimum, but adding over 420 to a plain hook.
        var d = Bite(Current(Galadion(815), 100, 16, Northern), Tug.Strong, 4.8f, Kit.Ragworm);
        Assert.Equal(HookKind.TripleHook, d.Kind);
        Assert.Contains("over a plain hook", d.Why);
        // Gugrusaurus (79 x 6 = 474) alone, with and without Prize Catch (by day: at sunset the GP would be kept for a
        // Coral Seadragon).
        var snap = new Snap { Main = 243, Spectral = 244, Time = TimeOfDay.Day, Gp = 870, MaxGp = 1032, CurrentBait = Kit.Ragworm };
        Assert.Equal(HookKind.TripleHook, Bite(Current(snap, 80, 40), Tug.Ferocious, 7f, Kit.Ragworm).Kind);
        snap.PrizeActive = true;
        Assert.Equal(HookKind.TripleHook, Bite(Current(snap, 80, 40), Tug.Ferocious, 7f, Kit.Ragworm).Kind);
    }

    [Fact]
    public void Prize_catch_in_a_current_keeps_the_triple_hooks_gp()
    {
        var snap = Galadion(900).Spectralize(100);
        Assert.Equal(PrizeCatch, Assert.IsType<UseFishingAction>(Kit.Engine().NextAction(snap.Build())).ActionId);
        snap.Gp = 880;
        Assert.False(Kit.Engine().NextAction(snap.Build()) is UseFishingAction { ActionId: PrizeCatch });
    }

    [Fact]
    public void The_voyages_last_gp_goes_on_prize_catch_and_a_triple_hook()
    {
        // Southern Strait at night as the last stop: nothing seven at a time, so GP held in the current is lost.
        var snap = new Snap { Main = 239, Spectral = 240, Time = TimeOfDay.Night, Gp = 1032, MaxGp = 1032, CurrentBait = Kit.Ragworm };
        var s = Current(snap, 27, 25);
        Assert.Equal(PrizeCatch, Assert.IsType<UseFishingAction>(Kit.Engine().NextAction(s)).ActionId);
        snap.Gp = 832;
        snap.PrizeActive = true;
        var d = Bite(Current(snap, 27, 25), Tug.Weak, 5.6f, Kit.Ragworm);
        Assert.Equal(HookKind.TripleHook, d.Kind);
        Assert.Contains("would go unused", d.Why);
    }

    [Fact]
    public void A_missing_fish_at_this_stop_keeps_the_stricter_triple_hook()
    {
        // As the Ghost Shark above, with Sothis missing here: no Triple Hook that would not have been used before.
        var snap = Galadion(815);
        snap.Time = TimeOfDay.Night;
        Assert.Equal(HookKind.TripleHook, Bite(Current(snap, 100, 40), Tug.Strong, 4.8f, Kit.Ragworm).Kind);
        snap.MissingOnly("Sothis");
        Assert.NotEqual(HookKind.TripleHook, Bite(Current(snap, 100, 40), Tug.Strong, 4.8f, Kit.Ragworm).Kind);
    }

    [Fact]
    public void Gp_is_left_for_a_later_stops_missing_fish()
    {
        // A current late in the stop: a Triple Hook now would reach the next stop, where Coral Manta bites, short.
        var later = new StopInfo(1, 2, 239, 240, TimeOfDay.Night, "Southern Strait");
        var snap = Galadion(750).With(2613, 20);
        snap.Spectralize(60);
        snap.ZoneLeft = 90;
        var s = snap.Build() with { LaterStops = new[] { later }, IsInFishLog = _ => true };
        Assert.Equal(HookKind.TripleHook, Bite(s, Tug.Strong, 4.8f, Kit.Ragworm).Kind);
        // Points at this stop (nothing missing here), Coral Manta not in the log.
        var missing = Kit.Id("Coral Manta");
        Assert.NotEqual(HookKind.TripleHook, Bite(s with { IsInFishLog = id => id != missing }, Tug.Strong, 4.8f, Kit.Ragworm).Kind);
        // Early enough in the stop the GP is back by then.
        snap.ZoneLeft = 300;
        var early = snap.Build() with { LaterStops = new[] { later }, IsInFishLog = id => id != missing };
        Assert.Equal(HookKind.TripleHook, Bite(early, Tug.Strong, 4.8f, Kit.Ragworm).Kind);
    }

    [Fact]
    public void Leveling_is_unchanged()
    {
        var snap = Galadion(815);
        snap.Goal = Goal.Leveling;
        var d = Bite(Current(snap, 100, 16, Northern), Tug.Weak, 3f, Kit.Ragworm);
        Assert.Equal(HookKind.TripleHook, d.Kind);
        Assert.Contains("for leveling", d.Why);
    }
}

/// <summary>
/// A chase for a missing Coral Manta (08:00 voyage of 2026-12-21, Southern Strait at night) is what it was before the
/// Triple Hook changes: these pass unchanged against 0.1.71.
/// </summary>
public class CoralMantaChaseUnchangedTests
{
    private const uint Chum = 4104, PrizeCatch = 26806;
    private const uint Cage = 2613;

    private static Snap Manta(int gp = 1000)
    {
        var s = new Snap { Main = 239, Spectral = 240, Time = TimeOfDay.Night, Gp = gp, MaxGp = 1032, CurrentBait = Kit.Ragworm }
            .With(Cage, 20).MissingOnly("Coral Manta");
        return s.Spectralize(110);
    }

    private static Dictionary<uint, int> Two() => new() { [Kit.Id("Great Grandmarlin")] = 2 };

    [Fact]
    public void Building_the_intuition_casts_and_hooks_as_before()
    {
        var e = Kit.Engine();
        var a = Assert.IsType<Cast>(e.NextAction(Manta(900).Build()));
        Assert.Contains("needs Great Grandmarlin 0/2", a.Why);
        var d = e.OnBite(Manta(900).Build(), Tug.Weak, 4.7f, Kit.Ragworm);
        Assert.Equal(HookKind.Hook, d.Kind);
        Assert.Contains("next step of the plan", d.Why);
        Assert.Equal(Chum, Assert.IsType<UseFishingAction>(Kit.Engine().NextAction(Manta(1032).Build())).ActionId);
    }

    [Fact]
    public void Prize_catch_for_the_mooch_source_is_unchanged()
    {
        var s = Manta(600);
        s.MoochIIReady = false;
        var a = Assert.IsType<UseFishingAction>(Kit.Engine().NextAction(s.Build()));
        Assert.Equal(PrizeCatch, a.ActionId);
        Assert.Contains("to be mooched", a.Why);
    }

    [Fact]
    public void With_intuition_up_the_cage_feeder_goes_out_under_chum()
    {
        var s = Manta(700);
        s.Intuition = true;
        s.IntuitionLeft = 15;
        s.EarnedBy = Two();
        var change = Assert.IsType<ChangeBait>(Kit.Engine().NextAction(s.Build()));
        Assert.Equal(Cage, change.BaitId);
        s.CurrentBait = Cage;
        Assert.Equal(Chum, Assert.IsType<UseFishingAction>(Kit.Engine().NextAction(s.Build())).ActionId);
        Assert.Equal(HookKind.LetGo, Kit.Engine().OnBite(s.Build(), Tug.Strong, 3f, Cage).Kind);
        Assert.Equal(HookKind.Hook, Kit.Engine().OnBite(s.Build(), Tug.Ferocious, 10f, Cage).Kind);
    }
}
