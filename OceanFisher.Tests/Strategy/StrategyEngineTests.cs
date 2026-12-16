using System;
using System.Collections.Generic;
using System.Linq;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

public class StrategyEngineTests
{
    private static uint BaitOf(FishingAction a) => a switch
    {
        ChangeBait cb => cb.BaitId,
        _ => throw new Xunit.Sdk.XunitException("expected ChangeBait, got " + a),
    };

    /// <summary>Bait of a Cast/ChangeBait decision given the current bait.</summary>
    private static uint Chosen(FishingAction a, uint current) => a is ChangeBait cb ? cb.BaitId
        : a is Cast ? current : throw new Xunit.Sdk.XunitException("expected Cast/ChangeBait, got " + a);

    private static IEnumerable<uint> AllLogged(uint spot) => Kit.Db.FishAt(spot).Select(f => f.ItemId);

    // ------------------------------------------------------------------------------------------ bait choice

    [Fact]
    public void Normal_water_bait_matches_independent_points_per_second()
    {
        // Clear weather, daytime, Galadion Bay: recompute points/s straight from the pools and compare.
        var snap = new Snap { Time = TimeOfDay.Day, ZoneLeft = 80 };   // too short for a Drunkfish chase
        var a = Kit.Engine().NextAction(snap.Build());
        var chosen = Chosen(a, 0);

        double Rate(uint bait)
        {
            var pool = Kit.Db.Pool(237, bait)!;
            double num = 0, den = 0;
            foreach (var f in Kit.Db.FishAt(237))
            {
                if (f.NeedsIntuition || !f.Weather.Allows(1) || !pool.Catches.TryGetValue(f.ItemId, out var n)) continue;
                var mid = f.Baits.First(b => b.BaitId == bait).Bite!.Mid;
                num += n * f.Points;
                den += n * (2 + mid + 4);
            }
            return num / den;
        }
        var rates = new[] { Kit.Ragworm, Kit.Krill, Kit.Plump }.ToDictionary(b => b, Rate);
        Assert.True(rates[chosen] >= rates.Values.Max() * 0.9, $"chose {chosen}: {string.Join(", ", rates)}");
        Assert.Contains("points/s", a.Why);
    }

    [Fact]
    public void Only_one_bait_in_bag_is_used()
    {
        var a = Kit.Engine().NextAction(new Snap { Time = TimeOfDay.Day }.Only(Kit.Plump).Build());
        Assert.Equal(Kit.Plump, BaitOf(a));
    }

    [Fact]
    public void Already_on_the_right_bait_just_casts()
    {
        var snap = new Snap { Time = TimeOfDay.Day };
        var first = Kit.Engine().NextAction(snap.Build());
        snap.CurrentBait = BaitOf(first);
        var second = Kit.Engine().NextAction(snap.Build());
        Assert.IsType<Cast>(second);
    }

    [Fact]
    public void Out_of_bait_waits()
    {
        var a = Kit.Engine().NextAction(new Snap { Inventory = new() }.Build());
        var w = Assert.IsType<WaitAction>(a);
        Assert.Contains("Out of bait", w.Why);
    }

    [Fact]
    public void Wrong_bait_only_in_bag_waits()
    {
        // Only a bait that no fish at this spot uses.
        var a = Kit.Engine().NextAction(new Snap().Only(2619).Build());
        Assert.IsType<WaitAction>(a);
    }

    [Fact]
    public void Zone_nearly_over_waits()
    {
        var a = Kit.Engine().NextAction(new Snap { ZoneLeft = 5 }.Build());
        var w = Assert.IsType<WaitAction>(a);
        Assert.Contains("5 s", w.Why);
        // Even a cordial is not worth it then.
        Assert.IsType<WaitAction>(Kit.Engine().NextAction(new Snap { ZoneLeft = 5, Gp = 100 }.With(12669, 3).Build()));
    }

    // ------------------------------------------------------------------------------------------ spectral points

    [Fact]
    public void Spectral_sunset_points_picks_plump_worm_and_triple_hooks_funnel_shark()
    {
        var engine = Kit.Engine();
        var snap = new Snap { Time = TimeOfDay.Sunset }.Spectralize();
        var a = engine.NextAction(snap.Build());
        Assert.Equal(Kit.Plump, BaitOf(a));
        Assert.Contains("Funnel Shark", a.Why);
        Assert.Contains("Plump Worm", a.Why);

        snap.CurrentBait = Kit.Plump;
        var d = engine.OnBite(snap.Build(), Tug.Ferocious, 9f, Kit.Plump);
        Assert.Equal(HookKind.TripleHook, d.Kind);
        Assert.Equal(Kit.Id("Funnel Shark"), d.LikelyFish);
    }

    [Fact]
    public void Triple_hook_needs_gp_and_falls_back_to_double_or_plain_hook()
    {
        var engine = Kit.Engine();
        var snap = new Snap { Time = TimeOfDay.Sunset, Gp = 500, CurrentBait = Kit.Plump }.Spectralize();
        Assert.Equal(HookKind.DoubleHook, engine.OnBite(snap.Build(), Tug.Ferocious, 9f, Kit.Plump).Kind);
        snap.Gp = 300;
        Assert.Equal(HookKind.Hook, engine.OnBite(snap.Build(), Tug.Ferocious, 9f, Kit.Plump).Kind);
        // Setting off.
        snap.Gp = 1000;
        var off = Kit.Engine(new StrategySettings { UseTripleHook = false });
        Assert.Equal(HookKind.DoubleHook, off.OnBite(snap.Build(), Tug.Ferocious, 9f, Kit.Plump).Kind);
    }

    [Fact]
    public void Triple_hook_not_used_in_normal_water()
    {
        var snap = new Snap { Time = TimeOfDay.Sunset, Gp = 1500, MaxGp = 1500, CurrentBait = Kit.Krill };
        var d = Kit.Engine().OnBite(snap.Build(), Tug.Strong, 25f, Kit.Krill);
        Assert.NotEqual(HookKind.TripleHook, d.Kind);
    }

    [Fact]
    public void Low_value_spectral_bite_uses_plain_hook_below_threshold()
    {
        // Heavenskey (67 x 3 = 201) with Glowworm/Ragworm at 2 s: below 700, TH not worth it.
        var snap = new Snap { Time = TimeOfDay.Day, CurrentBait = Kit.Ragworm }.Spectralize();
        var d = Kit.Engine().OnBite(snap.Build(), Tug.Weak, 2.5f, Kit.Ragworm);
        Assert.NotEqual(HookKind.TripleHook, d.Kind);
    }

    [Fact]
    public void Legendary_and_intuition_fish_are_never_multi_hooked()
    {
        var engine = Kit.Engine();
        var night = new Snap { Time = TimeOfDay.Night, CurrentBait = Kit.Glowworm, Intuition = true, IntuitionLeft = 12 }.Spectralize();
        var d = engine.OnBite(night.Build(), Tug.Ferocious, 12f, Kit.Glowworm);
        Assert.Equal(HookKind.Hook, d.Kind);
        Assert.Equal(Kit.Id("Sothis"), d.LikelyFish);

        var drunk = new Snap { Time = TimeOfDay.Day, CurrentBait = Kit.Krill, Intuition = true, IntuitionLeft = 40, Gp = 1500, MaxGp = 1500 };
        drunk.Caught[Kit.Id("Galadion Chovy")] = 3;
        var d2 = engine.OnBite(drunk.Build(), Tug.Ferocious, 22f, Kit.Krill);
        Assert.Equal(HookKind.Hook, d2.Kind);
    }

    [Fact]
    public void Identical_cast_is_used_on_a_high_value_catch_and_then_the_same_fish_gets_the_triple_hook()
    {
        var funnel = Kit.Id("Funnel Shark");
        var snap = new Snap { Time = TimeOfDay.Sunset, Gp = 1100, MaxGp = 1100, CurrentBait = Kit.Plump, Last = funnel, CanIdentical = true }
            .Spectralize(100);
        var a = Kit.Engine().NextAction(snap.Build());
        var use = Assert.IsType<UseFishingAction>(a);
        Assert.Equal(Kit.IdenticalCast, use.ActionId);

        // Not enough GP for IC + TH: no Identical Cast (Prize Catch may still go on).
        snap.Gp = 900;
        Assert.False(Kit.Engine().NextAction(snap.Build()) is UseFishingAction { ActionId: Kit.IdenticalCast });

        // Identical Cast running: keep the bait, cast; the bite is then judged as the last fish whatever tug/time say.
        snap.Gp = 800;
        snap.IdenticalActive = true;
        snap.CanIdentical = false;
        Assert.IsType<Cast>(Kit.Engine().NextAction(snap.Build()));
        var d = Kit.Engine().OnBite(snap.Build(), Tug.Ferocious, 2f, Kit.Plump);
        Assert.Equal(HookKind.TripleHook, d.Kind);
        Assert.Equal(funnel, d.LikelyFish);
    }

    [Fact]
    public void Identical_cast_not_used_for_cheap_fish_or_late_in_the_current()
    {
        var snap = new Snap { Time = TimeOfDay.Day, Gp = 1400, MaxGp = 1500, CurrentBait = Kit.Ragworm, Last = Kit.Id("Heavenskey"), CanIdentical = true }
            .Spectralize(100);
        Assert.False(Kit.Engine().NextAction(snap.Build()) is UseFishingAction { ActionId: Kit.IdenticalCast });
        var late = new Snap { Time = TimeOfDay.Sunset, Gp = 1400, MaxGp = 1500, CurrentBait = Kit.Plump, Last = Kit.Id("Funnel Shark"), CanIdentical = true }
            .Spectralize(10);
        Assert.False(Kit.Engine().NextAction(late.Build()) is UseFishingAction { ActionId: Kit.IdenticalCast });
    }

    // ------------------------------------------------------------------------------------------ GP

    [Fact]
    public void Double_hook_in_normal_water_keeps_the_triple_hook_reserve()
    {
        var engine = Kit.Engine();
        // Cyan Octopus (59 x 4 = 236) is a Double Hook candidate at 25 s with Krill.
        var snap = new Snap { Time = TimeOfDay.Day, Gp = 1000, MaxGp = 1500, CurrentBait = Kit.Krill };
        Assert.Equal(HookKind.Hook, engine.OnBite(snap.Build(), Tug.Strong, 25f, Kit.Krill).Kind);   // 1000 - 400 < 700
        snap.Gp = 1200;
        Assert.Equal(HookKind.DoubleHook, engine.OnBite(snap.Build(), Tug.Strong, 25f, Kit.Krill).Kind);
        // No spectral current can follow any more: spend freely. With a stop still to come, a Double Hook (a Triple
        // Hook would leave the next stop short of 700 GP)...
        snap.Gp = 1000;
        snap.ZoneLeft = 40;
        var later = new StopInfo(2, 6, 248, 249, TimeOfDay.Night, "Open Bloodbrine Sea");
        Assert.Equal(HookKind.DoubleHook, engine.OnBite(snap.Build() with { LaterStops = new[] { later } }, Tug.Strong, 25f, Kit.Krill).Kind);
        // ...on the last stop, a Triple Hook: GP left there is wasted.
        Assert.Equal(HookKind.TripleHook, engine.OnBite(snap.Build(), Tug.Strong, 25f, Kit.Krill).Kind);
        // Triple Hook off: nothing to reserve for.
        snap.ZoneLeft = 300;
        var noTh = Kit.Engine(new StrategySettings { UseTripleHook = false });
        Assert.Equal(HookKind.DoubleHook, noTh.OnBite(snap.Build(), Tug.Strong, 25f, Kit.Krill).Kind);
    }

    [Fact]
    public void Thaliaks_favor_at_three_stacks()
    {
        var snap = new Snap { Gp = 700, MaxGp = 1000, Stacks = 3 };
        var a = Kit.Engine().NextAction(snap.Build());
        Assert.Equal(Kit.Thaliak, Assert.IsType<UseFishingAction>(a).ActionId);
        snap.Stacks = 2;
        Assert.IsNotType<UseFishingAction>(Kit.Engine().NextAction(snap.Build()));
        snap.Stacks = 3;
        snap.Gp = 950;   // would overcap
        Assert.IsNotType<UseFishingAction>(Kit.Engine().NextAction(snap.Build()));
        Assert.IsNotType<UseFishingAction>(Kit.Engine(new StrategySettings { UseThaliaksFavor = false })
            .NextAction(new Snap { Gp = 700, Stacks = 3 }.Build()));
    }

    [Fact]
    public void Cordial_when_gp_is_low_prefers_hq()
    {
        var snap = new Snap { Gp = 500, MaxGp = 1000 }.With(12669, 2).With(1012669, 1);
        var a = Kit.Engine().NextAction(snap.Build());
        Assert.Equal(1012669u, Assert.IsType<UseItem>(a).ItemId);

        snap.Inventory.Remove(1012669);
        Assert.Equal(12669u, Assert.IsType<UseItem>(Kit.Engine().NextAction(snap.Build())).ItemId);

        // Plenty of GP, no cordial needed; or none in the bag.
        Assert.IsNotType<UseItem>(Kit.Engine().NextAction(new Snap { Gp = 800 }.With(12669, 2).Build()));
        Assert.IsNotType<UseItem>(Kit.Engine().NextAction(new Snap { Gp = 100 }.Build()));
        Assert.IsNotType<UseItem>(Kit.Engine(new StrategySettings { UseCordials = false })
            .NextAction(new Snap { Gp = 100 }.With(12669, 2).Build()));
    }

    [Fact]
    public void Cordial_in_a_spectral_current_when_short_of_triple_hook_gp()
    {
        var snap = new Snap { Gp = 600, MaxGp = 800, Time = TimeOfDay.Sunset }.With(6141, 1).Spectralize();
        Assert.Equal(6141u, Assert.IsType<UseItem>(Kit.Engine().NextAction(snap.Build())).ItemId);
    }

    // ------------------------------------------------------------------------------------------ intuition chases

    [Fact]
    public void Sothis_chase_builds_intuition_then_uses_glowworm()
    {
        var engine = Kit.Engine();
        var heaven = Kit.Id("Heavenskey");
        var print = Kit.Id("Navigator's Print");
        var snap = new Snap { Time = TimeOfDay.Night, CurrentBait = Kit.Krill }.Spectralize(200).MissingOnly("Sothis");

        // Needs 2 Heavenskey: fish for them with a bait that is not the reserved Glowworm.
        var a = engine.NextAction(snap.Build());
        Assert.Contains("Heavenskey", a.Why);
        Assert.Contains("Sothis", a.Why);
        Assert.NotEqual(Kit.Glowworm, Chosen(a, Kit.Krill));

        // Heavenskey done: the Print is next.
        snap.Caught[heaven] = 2;
        var b = engine.NextAction(snap.Build());
        Assert.Contains("Navigator's Print", b.Why);
        Assert.NotEqual(Kit.Glowworm, Chosen(b, Kit.Krill));

        // Intuition is on: switch to Glowworm for Sothis.
        snap.Caught[print] = 1;
        snap.Intuition = true;
        snap.IntuitionLeft = 15;
        var c = engine.NextAction(snap.Build());
        Assert.Equal(Kit.Glowworm, BaitOf(c));
        Assert.Contains("Sothis", c.Why);
        snap.CurrentBait = Kit.Glowworm;
        // Chum first (the intuition is short), then the cast.
        Assert.Equal(4104u, Assert.IsType<UseFishingAction>(engine.NextAction(snap.Build())).ActionId);
        snap.ChumActive = true;
        Assert.IsType<Cast>(engine.NextAction(snap.Build()));
    }

    [Fact]
    public void Sothis_is_not_chased_without_glowworm_or_outside_night()
    {
        var engine = Kit.Engine();
        var noGlow = new Snap { Time = TimeOfDay.Night, CurrentBait = Kit.Krill }.Spectralize(115);
        noGlow.Inventory.Remove(Kit.Glowworm);
        Assert.DoesNotContain("Sothis", engine.NextAction(noGlow.Build()).Why);

        foreach (var t in new[] { TimeOfDay.Day, TimeOfDay.Sunset })
        {
            var s = new Snap { Time = t, CurrentBait = Kit.Krill }.Spectralize(115);
            Assert.DoesNotContain("Sothis", engine.NextAction(s.Build()).Why);
        }

        var off = Kit.Engine(new StrategySettings { ChaseBlueFishInPointsMode = false });
        Assert.DoesNotContain("Sothis", off.NextAction(new Snap { Time = TimeOfDay.Night, CurrentBait = Kit.Krill }.Spectralize(115).Build()).Why);

        // Hopeless: not enough spectral time left to build the intuition.
        Assert.DoesNotContain("Sothis", engine.NextAction(new Snap { Time = TimeOfDay.Night, CurrentBait = Kit.Krill }.Spectralize(12).Build()).Why);
    }

    [Fact]
    public void Missing_blue_fish_is_chased_even_when_blue_chasing_is_off_in_points_mode()
    {
        var off = Kit.Engine(new StrategySettings { ChaseBlueFishInPointsMode = false });
        var snap = new Snap { Goal = Goal.MissingFish, Time = TimeOfDay.Night, CurrentBait = Kit.Krill }.Spectralize(200);
        Assert.Contains("Sothis", off.NextAction(snap.Build()).Why);
        // Already logged: no chase for the sake of the log.
        snap.Logged.Add(Kit.Id("Sothis"));
        AllLogged(238).ToList().ForEach(i => snap.Logged.Add(i));
        Assert.DoesNotContain("Sothis", off.NextAction(snap.Build()).Why);
    }

    [Fact]
    public void Drunkfish_chase_in_normal_water_steps()
    {
        var engine = Kit.Engine();
        var chovy = Kit.Id("Galadion Chovy");
        var snap = new Snap { Time = TimeOfDay.Day, CurrentBait = Kit.Krill, ZoneLeft = 400 };

        var a = engine.NextAction(snap.Build());
        Assert.Contains("Drunkfish", a.Why);
        Assert.Contains("Galadion Chovy 0/3", a.Why);

        snap.Caught[chovy] = 2;
        Assert.Contains("Galadion Chovy 2/3", engine.NextAction(snap.Build()).Why);

        // Intuition on: Krill is the only bait for Drunkfish.
        snap.Caught[chovy] = 3;
        snap.Intuition = true;
        snap.IntuitionLeft = 55;
        snap.CurrentBait = Kit.Ragworm;
        var c = engine.NextAction(snap.Build());
        Assert.Equal(Kit.Krill, BaitOf(c));
        Assert.Contains("Drunkfish", c.Why);

        // Too little time left in the zone for a green chase.
        var late = new Snap { Time = TimeOfDay.Day, CurrentBait = Kit.Krill, ZoneLeft = 60 };
        Assert.DoesNotContain("Drunkfish", engine.NextAction(late.Build()).Why);
    }

    [Fact]
    public void Chase_is_skipped_when_the_needed_bait_is_missing()
    {
        // Drunkfish needs Krill; with only Ragworm the chase cannot finish.
        var snap = new Snap { Time = TimeOfDay.Day, ZoneLeft = 240 }.Only(Kit.Ragworm);
        Assert.DoesNotContain("Drunkfish", Kit.Engine().NextAction(snap.Build()).Why);
    }

    // ------------------------------------------------------------------------------------------ missing fish

    [Fact]
    public void Missing_fish_goal_picks_the_bait_of_the_uncaught_fish_and_reels_in_after_its_window()
    {
        var swimmer = Kit.Id("Heavenswimmer");
        var snap = new Snap { Goal = Goal.MissingFish, Time = TimeOfDay.Day, CurrentBait = 0 };
        foreach (var id in AllLogged(237).Where(i => i != swimmer)) snap.Logged.Add(id);

        var engine = Kit.Engine();
        var a = engine.NextAction(snap.Build());
        var bait = Chosen(a, 0);
        Assert.Contains(Kit.Db.Fish(swimmer)!.Baits, b => b.BaitId == bait);
        Assert.Contains("Heavenswimmer", a.Why);

        // The line is in the water; the only wanted fish bites at 15-25 s with Ragworm / Krill.
        snap.CurrentBait = bait;
        var s = snap.Build();
        var window = Kit.Db.Fish(swimmer)!.Baits.First(b => b.BaitId == bait).Bite!;
        Assert.False(engine.ShouldReelIn(s, window.Max!.Value - 1, bait, false));
        Assert.True(engine.ShouldReelIn(s, window.Max!.Value + 3, bait, false));
    }

    [Fact]
    public void Missing_fish_with_intuition_active_reels_in_after_the_target_window()
    {
        var chovy = Kit.Id("Galadion Chovy");
        var snap = new Snap { Goal = Goal.MissingFish, Time = TimeOfDay.Day, CurrentBait = Kit.Krill, Intuition = true, IntuitionLeft = 50 };
        snap.Caught[chovy] = 3;
        foreach (var id in AllLogged(237).Where(i => i != Kit.Id("Drunkfish"))) snap.Logged.Add(id);
        var engine = Kit.Engine();
        var a = engine.NextAction(snap.Build());
        Assert.Contains("Drunkfish", a.Why);
        var max = Kit.Db.Fish(Kit.Id("Drunkfish"))!.Baits.Single().Bite!.Max!.Value;
        Assert.False(engine.ShouldReelIn(snap.Build(), max, Kit.Krill, false));
        Assert.True(engine.ShouldReelIn(snap.Build(), max + 3, Kit.Krill, false));
    }

    [Fact]
    public void Open_ended_windows_never_reel_in()
    {
        var snap = new Snap { Goal = Goal.MissingFish, Time = TimeOfDay.Night, CurrentBait = Kit.Glowworm, Intuition = true, IntuitionLeft = 14 }.Spectralize();
        snap.Caught[Kit.Id("Heavenskey")] = 2;
        snap.Caught[Kit.Id("Navigator's Print")] = 1;
        Assert.False(Kit.Engine().ShouldReelIn(snap.Build(), 90f, Kit.Glowworm, true));
    }

    [Fact]
    public void Missing_fish_with_everything_logged_behaves_like_points()
    {
        var points = new Snap { Time = TimeOfDay.Day, ZoneLeft = 60 };
        var missing = new Snap { Goal = Goal.MissingFish, Time = TimeOfDay.Day, ZoneLeft = 60 };
        foreach (var id in AllLogged(237).Concat(AllLogged(238))) missing.Logged.Add(id);
        var a = Kit.Engine().NextAction(points.Build());
        var b = Kit.Engine().NextAction(missing.Build());
        Assert.Equal(Chosen(a, 0), Chosen(b, 0));
    }

    [Fact]
    public void Missing_fish_does_not_multi_hook_a_missing_fish_but_logged_ones_still_get_hooks()
    {
        var snap = new Snap { Goal = Goal.MissingFish, Time = TimeOfDay.Sunset, CurrentBait = Kit.Plump }.Spectralize();
        // Funnel Shark is missing: plain Hook.
        Assert.Equal(HookKind.Hook, Kit.Engine().OnBite(snap.Build(), Tug.Ferocious, 9f, Kit.Plump).Kind);
        // Logged: points are free, TH.
        foreach (var id in AllLogged(238)) snap.Logged.Add(id);
        Assert.Equal(HookKind.TripleHook, Kit.Engine().OnBite(snap.Build(), Tug.Ferocious, 9f, Kit.Plump).Kind);
    }

    // ------------------------------------------------------------------------------------------ mooching

    private static Snap Placodus() => new()
    {
        Main = 250, Spectral = 251, Time = TimeOfDay.Sunset, CurrentBait = Kit.Krill,
    };

    [Fact]
    public void Placodus_mooch_after_rothlyt_mussel()
    {
        var mussel = Kit.Id("Rothlyt Mussel");
        var snap = Placodus().Spectralize(200);
        snap.Last = mussel;
        snap.CanMooch = true;
        var a = Kit.Engine().NextAction(snap.Build());
        var m = Assert.IsType<Mooch>(a);
        Assert.False(m.UseMoochII);
        Assert.Contains("Trollfish", m.Why);   // first Trollfish: intuition for Placodus

        // Only Mooch II available.
        snap.CanMooch = false;
        snap.CanMooch2 = true;
        Assert.True(Assert.IsType<Mooch>(Kit.Engine().NextAction(snap.Build())).UseMoochII);

        // After a Trollfish (intuition on): fish a Mussel again, then mooch it for Placodus.
        var troll = Kit.Id("Trollfish");
        snap.CanMooch2 = false;
        snap.Last = troll;
        snap.Caught[troll] = 1;
        snap.Intuition = true;
        snap.IntuitionLeft = 40;
        Assert.IsNotType<Mooch>(Kit.Engine().NextAction(snap.Build()));
        snap.CanMooch = true;
        snap.Last = mussel;
        Assert.Contains("Placodus", Assert.IsType<Mooch>(Kit.Engine().NextAction(snap.Build())).Why);
    }

    [Fact]
    public void Placodus_chase_without_a_mussel_in_hand_casts_a_bait()
    {
        var snap = Placodus().Spectralize(200).MissingOnly("Placodus");
        var a = Kit.Engine().NextAction(snap.Build());
        Assert.IsNotType<Mooch>(a);
        Assert.Contains("Placodus", a.Why);
        var bait = Chosen(a, Kit.Krill);
        Assert.Contains(Kit.Db.Fish(Kit.Id("Rothlyt Mussel"))!.Baits, b => b.BaitId == bait);
    }

    [Fact]
    public void Deep_mooch_chain_for_akupara()
    {
        // Akupara (spectral, Sunset): 2 Cieldalaes Roosterfish give intuition, then mooch a Roosterfish.
        var rooster = Kit.Id("Cieldalaes Roosterfish");
        var pen = Kit.Id("Captain's Pen");
        var akupara = Kit.Id("Akupara");
        var engine = Kit.Engine();
        var snap = new Snap { Main = 334, Spectral = 335, Time = TimeOfDay.Sunset, CurrentBait = Kit.Krill }.Spectralize(240).MissingOnly("Akupara");

        var a = engine.NextAction(snap.Build());
        Assert.Contains("Akupara", a.Why);
        Assert.Contains("Cieldalaes Roosterfish 0/2", a.Why);

        // A Captain's Pen in hand: mooch it into a Roosterfish.
        snap.Last = pen;
        snap.CanMooch = true;
        var m = Assert.IsType<Mooch>(engine.NextAction(snap.Build()));
        Assert.Contains("Cieldalaes Roosterfish", m.Why);

        // Intuition from 2 Roosterfish, a third one in hand: mooch it for Akupara.
        snap.Caught[rooster] = 2;
        snap.Intuition = true;
        snap.IntuitionLeft = 14;
        snap.Last = rooster;
        var m2 = Assert.IsType<Mooch>(engine.NextAction(snap.Build()));
        Assert.Contains("Akupara", m2.Why);

        // The full chain is discoverable by the path finder: bait > Captain's Pen > Roosterfish > Akupara.
        var ev = new BaitEvaluator(Kit.Db, new Availability(Kit.Db), new StrategySettings());
        var pf = new PathFinder(Kit.Db, ev);
        var s = new Snap { Main = 334, Spectral = 335, Time = TimeOfDay.Sunset, Intuition = true, IntuitionLeft = 14 }.Spectralize().Only(Kit.Ragworm).Build();
        var path = pf.Find(s, EvalContext.From(s, new StrategySettings()), Kit.Db.Fish(akupara)!);
        Assert.NotNull(path);
        Assert.Equal(akupara, path!.Last.Catch.ItemId);
        Assert.Contains(path.Steps, st => st.IsMooch);
    }

    [Fact]
    public void Mooching_is_skipped_when_a_bait_has_a_better_rate()
    {
        // A Galadion Goby (10 points) is not worth mooching; there is no mooch pool for it anyway.
        var snap = new Snap { Time = TimeOfDay.Day, Last = Kit.Id("Galadion Goby"), CanMooch = true };
        Assert.IsNotType<Mooch>(Kit.Engine().NextAction(snap.Build()));
    }

    // ------------------------------------------------------------------------------------------ leveling, missions

    [Fact]
    public void Leveling_double_hooks_cheap_fish_that_points_mode_would_hook_plain()
    {
        // At 10 s with Krill the bite is a weak one: Galadion Chovy or Rosy Bream (11 x 2, 34 x 4).
        var points = new Snap { Time = TimeOfDay.Day, CurrentBait = Kit.Krill, Gp = 1500, MaxGp = 1500 };
        Assert.Equal(HookKind.Hook, Kit.Engine().OnBite(points.Build(), Tug.Weak, 10f, Kit.Krill).Kind);
        var lvl = new Snap { Goal = Goal.Leveling, Time = TimeOfDay.Day, CurrentBait = Kit.Krill, Gp = 1500, MaxGp = 1500 };
        Assert.Equal(HookKind.DoubleHook, Kit.Engine().OnBite(lvl.Build(), Tug.Weak, 10f, Kit.Krill).Kind);
    }

    [Fact]
    public void Leveling_values_catches_so_it_prefers_fast_baits_more_than_points_does()
    {
        // The per-fish bonus can only move the choice towards the bait with the shorter cycle.
        var evaluator = new BaitEvaluator(Kit.Db, new Availability(Kit.Db), new StrategySettings());
        EvalContext Ctx(Goal g) => new(237, TimeOfDay.Day, 1, false, false, g, false, false, Array.Empty<Mission>(), _ => true);
        foreach (var b in new[] { Kit.Ragworm, Kit.Krill, Kit.Plump })
        {
            var p = evaluator.Evaluate(Ctx(Goal.Points), b);
            var l = evaluator.Evaluate(Ctx(Goal.Leveling), b);
            // Leveling value = points + 40 per fish: rate rises by 40 / avg cycle at least.
            Assert.True(l.EvPerSec > p.EvPerSec + 40 / (l.AvgCycle + 1) * 0.8, $"{b}: {p.EvPerSec} vs {l.EvPerSec}");
        }
    }

    [Fact]
    public void Leveling_and_points_choose_different_baits_when_catch_count_matters()
    {
        // Galadion spectral by day: Points gambles on Ragworm (Nimble Dancer, big TH), Leveling takes Plump Worm
        // (Ghost Shark, many fast catches).
        var points = Kit.Engine().NextAction(new Snap { Time = TimeOfDay.Day }.Spectralize().Build());
        var lvl = Kit.Engine().NextAction(new Snap { Goal = Goal.Leveling, Time = TimeOfDay.Day }.Spectralize().Build());
        Assert.Equal(Kit.Ragworm, BaitOf(points));
        Assert.Equal(Kit.Plump, BaitOf(lvl));
    }

    [Fact]
    public void Missions_boost_the_value_of_fish_that_advance_them()
    {
        var evaluator = new BaitEvaluator(Kit.Db, new Availability(Kit.Db), new StrategySettings());
        var shark = Kit.Db.Fish(Kit.Id("Tarnished Shark"))!;
        var goby = Kit.Db.Fish(Kit.Id("Galadion Goby"))!;
        var missions = new[]
        {
            new Mission(1, "Catch sharks", MissionKind.Category, Tug.Unknown, 0, new uint[] { 14 }, 3, 1),
            new Mission(2, "ferocious", MissionKind.Tug, Tug.Ferocious, 0, Array.Empty<uint>(), 3, 0),
            new Mission(3, "stars", MissionKind.MinStars, Tug.Unknown, 2, Array.Empty<uint>(), 3, 3),   // done: ignored
        };
        var ctx = new EvalContext(237, TimeOfDay.Day, 1, false, false, Goal.Points, false, false, missions, _ => true);
        Assert.Equal(2, evaluator.MissionsAdvanced(ctx, shark));
        Assert.Equal(0, evaluator.MissionsAdvanced(ctx, goby));
        // Real multipliers, not capped: 34 points plus 5% of 12,000 over 2 sharks and over 3 ferocious bites.
        Assert.Equal(34 + 600.0 / 2 + 600.0 / 3, evaluator.Value(ctx, shark, 1), 6);
        Assert.Equal(10.0, evaluator.Value(ctx, goby, 1), 6);
    }

    // ------------------------------------------------------------------------------------------ spectral rest, describe

    [Fact]
    public void Line_cast_in_normal_water_is_reeled_in_when_the_spectral_current_starts()
    {
        var engine = Kit.Engine();
        var snap = new Snap { Time = TimeOfDay.Sunset, CurrentBait = Kit.Krill }.Spectralize();
        Assert.True(engine.ShouldReelIn(snap.Build(), 3f, Kit.Krill, castInSpectral: false));
        Assert.False(engine.ShouldReelIn(snap.Build(), 3f, Kit.Krill, castInSpectral: true));
        var normal = new Snap { Time = TimeOfDay.Sunset, CurrentBait = Kit.Krill };
        Assert.False(engine.ShouldReelIn(normal.Build(), 3f, Kit.Krill, castInSpectral: false));
    }

    [Fact]
    public void Describe_is_one_readable_line()
    {
        var snap = new Snap { Time = TimeOfDay.Sunset }.Spectralize(72);
        var line = Kit.Engine().Describe(snap.Build());
        Assert.DoesNotContain('\n', line);
        Assert.Contains("Spectral", line);
        Assert.Contains("Plump Worm", line);
        Assert.Contains("Funnel Shark", line);
        Assert.Contains("1:12", line);
        Assert.StartsWith("Normal", Kit.Engine().Describe(new Snap { Time = TimeOfDay.Day }.Build()));
    }

    [Fact]
    public void Strategy_is_pure_same_inputs_same_outputs()
    {
        var snap = new Snap { Time = TimeOfDay.Sunset }.Spectralize();
        var e = Kit.Engine();
        Assert.Equal(e.NextAction(snap.Build()), e.NextAction(snap.Build()));
        Assert.Equal(e.OnBite(snap.Build(), Tug.Ferocious, 9f, Kit.Plump), e.OnBite(snap.Build(), Tug.Ferocious, 9f, Kit.Plump));
    }

    [Fact]
    public void Every_spot_time_and_goal_yields_an_action_without_throwing()
    {
        var engine = Kit.Engine();
        var spots = Kit.Db.AllFish.GroupBy(f => f.FishingSpotId).ToDictionary(g => g.Key, g => g.First().Spectral);
        var mains = spots.Where(k => !k.Value).Select(k => k.Key).OrderBy(x => x).ToList();
        var specs = spots.Where(k => k.Value).Select(k => k.Key).OrderBy(x => x).ToList();
        Assert.Equal(mains.Count, specs.Count);
        for (var i = 0; i < mains.Count; i++)
            foreach (var t in new[] { TimeOfDay.Day, TimeOfDay.Sunset, TimeOfDay.Night })
                foreach (var g in new[] { Goal.Points, Goal.MissingFish, Goal.Leveling })
                    foreach (var spec in new[] { false, true })
                    {
                        var s = new Snap { Main = mains[i], Spectral = specs[i], Time = t, Goal = g, InSpectral = spec, SpectralLeft = spec ? 100 : 0 };
                        foreach (var id in new uint[] { 2587, 2591, 2606, 2613, 12704, 27590, 36593, 29717 }) s.Inventory[id] = 5;
                        var f = s.Build();
                        Assert.NotNull(engine.NextAction(f));
                        Assert.NotNull(engine.Describe(f));
                        Assert.NotNull(engine.OnBite(f, Tug.Strong, 8f, Kit.Krill));
                        engine.ShouldReelIn(f, 30f, Kit.Krill, spec);
                    }
    }
}
