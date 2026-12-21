using System;
using System.Collections.Generic;
using System.Linq;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>Regression tests for the second code review (reel-in, usable actions, chases, data, bonuses).</summary>
public class ReviewFixTests
{
    private static uint BaitAfter(FishingAction a, uint current) => a is ChangeBait cb ? cb.BaitId : current;

    // ------------------------------------------------------------------ 1 reel-in keeps the plan step's window

    [Fact]
    public void Reel_in_waits_for_the_requirement_fish_of_the_plan()
    {
        // Sirensong Sea: Dusk Shark and Sirensong Mussel are missing, Poet's Pipe (needed twice for the Shark) is logged.
        var engine = Kit.Engine();
        var snap = new Snap { Goal = Goal.MissingFish, Main = 286, Spectral = 287, Time = TimeOfDay.Day, ZoneLeft = 3000 };
        foreach (var f in Kit.Db.FishAt(286).Concat(Kit.Db.FishAt(287))) snap.Logged.Add(f.ItemId);
        snap.Logged.Remove(Kit.Id("Dusk Shark"));
        snap.Logged.Remove(Kit.Id("Sirensong Mussel"));
        var a = engine.NextAction(snap.Build());
        Assert.Contains("Poet's Pipe", a.Why);
        var bait = snap.CurrentBait = BaitAfter(a, 0);
        var s = snap.Build();
        foreach (var t in new[] { 10f, 12f, 20f, 29f }) Assert.False(engine.ShouldReelIn(s, t, bait, false), $"{t} s");
        Assert.True(engine.ShouldReelIn(s, 32f, bait, false));
    }

    [Fact]
    public void Nothing_is_started_in_the_last_30_seconds_of_a_stop()
    {
        var engine = Kit.Engine();
        foreach (var left in new[] { 30f, 20f, 5f })
        {
            var s = new Snap { ZoneLeft = left, Gp = 1000, CurrentBait = Kit.Plump }.Build();
            Assert.IsType<WaitAction>(engine.NextAction(s));
        }
        Assert.IsNotType<WaitAction>(engine.NextAction(new Snap { ZoneLeft = 45, CurrentBait = Kit.Plump }.Build()));
    }

    // ------------------------------------------------------------------ 2 usable actions are not GP gated

    [Fact]
    public void Multi_hooks_are_gated_by_gp_in_the_strategy_not_by_the_usable_set()
    {
        var engine = Kit.Engine();
        var funnel = Kit.Id("Funnel Shark");
        var rich = new Snap { Time = TimeOfDay.Sunset, Gp = 1000, CurrentBait = Kit.Plump }.Spectralize();
        var poor = new Snap { Time = TimeOfDay.Sunset, Gp = 300, CurrentBait = Kit.Plump }.Spectralize();
        Assert.Contains(Kit.TripleHook, poor.Build().UsableActions);   // unlocked, GP is not the reader's business
        Assert.Equal(HookKind.TripleHook, engine.OnBite(rich.Build(), Tug.Ferocious, 9f, Kit.Plump).Kind);
        Assert.Equal(HookKind.Hook, engine.OnBite(poor.Build(), Tug.Ferocious, 9f, Kit.Plump).Kind);
        Assert.Equal(funnel, engine.OnBite(poor.Build(), Tug.Ferocious, 9f, Kit.Plump).LikelyFish);
    }

    [Fact]
    public void Bait_ev_counts_multi_hooks_only_with_enough_gp()
    {
        var st = new StrategySettings();
        var ev = new BaitEvaluator(Kit.Db, new Availability(Kit.Db), st);
        double Rate(int gp) => ev.Evaluate(EvalContext.From(
            new Snap { Time = TimeOfDay.Sunset, Gp = gp, CurrentBait = Kit.Plump }.Spectralize().Build(), st), Kit.Plump).EvPerSec;
        Assert.True(Rate(1000) > Rate(300) * 1.5, $"{Rate(1000)} vs {Rate(300)}");
        // 500 GP: Double Hook only (still better than nothing, worse than Triple Hook).
        Assert.InRange(Rate(500), Rate(300), Rate(1000));
    }

    [Fact]
    public void Identical_cast_needs_gp_even_though_it_is_usable()
    {
        var funnel = Kit.Id("Funnel Shark");
        var snap = new Snap { Time = TimeOfDay.Sunset, Gp = 1100, MaxGp = 1100, CurrentBait = Kit.Plump, Last = funnel, CanIdentical = true }
            .Spectralize(100);
        Assert.Contains(Kit.IdenticalCast, snap.Build().UsableActions);
        Assert.IsType<UseFishingAction>(Kit.Engine().NextAction(snap.Build()));
        snap.Gp = 600;
        Assert.Contains(Kit.IdenticalCast, snap.Build().UsableActions);
        Assert.IsNotType<UseFishingAction>(Kit.Engine().NextAction(snap.Build()));
    }

    // ------------------------------------------------------------------ 3 keep 700 GP for a Triple Hook

    [Fact]
    public void Double_hook_does_not_eat_the_gp_of_the_next_triple_hook()
    {
        var engine = Kit.Engine();
        var snap = new Snap { Time = TimeOfDay.Sunset, Gp = 1000, MaxGp = 1000, CurrentBait = Kit.Plump }.Spectralize(110);
        // Ghost Shark (strong, 3-4 s) would be a Double Hook, but a Funnel Shark Triple Hook is worth more.
        Assert.Equal(HookKind.Hook, engine.OnBite(snap.Build(), Tug.Strong, 3.5f, Kit.Plump).Kind);
        // With GP for this and still a Double Hook on a Funnel Shark, or nearly no current left, Ghost Shark (seven at
        // a time) is Triple Hooked.
        snap.Gp = 1100;
        Assert.Equal(HookKind.TripleHook, engine.OnBite(snap.Build(), Tug.Strong, 3.5f, Kit.Plump).Kind);
        // Nearly no current left: the GP has nothing better to wait for, and a Triple Hook beats a Double one.
        snap.Gp = 1000;
        snap.SpectralLeft = 12;
        Assert.Equal(HookKind.TripleHook, engine.OnBite(snap.Build(), Tug.Strong, 3.5f, Kit.Plump).Kind);
    }

    // ------------------------------------------------------------------ 4 chases use expected time

    [Fact]
    public void Chase_that_cannot_finish_in_expected_time_is_not_started()
    {
        // Dusk Shark (Sirensong, intuition) needs ~800 s in expectation: not in a 400 s zone (summing raw cycles said yes).
        var engine = Kit.Engine();
        var snap = new Snap { Main = 286, Spectral = 287, Time = TimeOfDay.Day, ZoneLeft = 400 };
        foreach (var id in new uint[] { 2587, 2591, 2606, 2613, 2619, 12704, 27590, 36593 }) snap.Inventory[id] = 5;
        Assert.DoesNotContain("Dusk Shark", engine.NextAction(snap.Build()).Why);
        snap.ZoneLeft = 3000;
        Assert.Contains("Dusk Shark", engine.NextAction(snap.Build()).Why);
        // Missing-fish goal chases whenever it fits.
        var missing = new Snap { Goal = Goal.MissingFish, Main = 286, Spectral = 287, Time = TimeOfDay.Day, ZoneLeft = 3000 };
        Assert.Contains("Dusk Shark", engine.NextAction(missing.Build()).Why);
    }

    [Fact]
    public void Blue_chase_needs_time_for_its_expected_length_and_beats_spectral_fishing()
    {
        var engine = Kit.Engine();
        Snap Missing(float left) => new Snap { Time = TimeOfDay.Night, CurrentBait = Kit.Krill }.Spectralize(left).MissingOnly("Sothis");
        // Missing: plenty of time, the chase is on (its 15 s intuition gives one try, about 1 in 10).
        var long1 = engine.NextAction(Missing(200).Build()).Why;
        Assert.Contains("Sothis", long1);
        Assert.Contains("10% it bites in one intuition", long1);
        // Its usual ~103 s doesn't fit 115 s, but the intuition may still come: a long shot.
        Assert.Contains("the intuition comes in the time left", engine.NextAction(Missing(115).Build()).Why);
        // No real chance of even the intuition: no chase.
        Assert.DoesNotContain("Sothis", engine.NextAction(Missing(30).Build()).Why);
        // Points goal in spectral: the chase is weighed against the Triple Hooks, and one try in ten isn't worth them.
        var points = new Snap { Time = TimeOfDay.Night, CurrentBait = Kit.Krill }.Spectralize(200);
        Assert.DoesNotContain("Sothis", engine.NextAction(points.Build()).Why);
    }

    // ------------------------------------------------------------------ 5 / 7 data

    [Fact]
    public void Akupara_is_mooch_only_and_teamcraft_only_mooch_fish_have_no_plain_baits()
    {
        var akupara = Kit.Db.Fish(Kit.Id("Akupara"))!;
        Assert.True(akupara.MoochOnly);
        Assert.Empty(akupara.Baits);
        Assert.NotEmpty(akupara.Mooches);
        var rooster = Kit.Db.Fish(Kit.Id("Cieldalaes Roosterfish"))!;
        Assert.True(rooster.MoochOnly);
        Assert.Empty(rooster.Baits);
    }

    [Fact]
    public void Thavnair_spectral_unknown_points_default_is_not_the_old_120_and_triple_hooks_are_allowed()
    {
        var f = Kit.Db.FishAt(337).First(x => !x.PointsKnown && x.Stars == 4 && !x.NeedsIntuition && x.TripleHookYield >= 3);
        Assert.NotEqual(120, f.Points);
        var snap = new Snap { Main = 336, Spectral = 337, Time = TimeOfDay.Day, Gp = 1000, CurrentBait = Kit.Krill }.Spectralize(110);
        Assert.True(f.Points * f.TripleHookYield < 700);   // would never qualify by points alone
        var tug = f.Tug;
        var bait = f.Baits.First().BaitId;
        snap.CurrentBait = bait;
        var mid = f.Baits.First().Bite!.Mid;
        var d = Kit.Engine().OnBite(snap.Build(), tug, mid, bait);
        Assert.Equal(HookKind.TripleHook, d.Kind);
    }

    // ------------------------------------------------------------------ 6 hook candidates need a listed bait

    [Fact]
    public void Fish_that_do_not_list_the_cast_bait_are_not_candidates()
    {
        var marlin = Kit.Id("Great Grandmarlin");
        foreach (var t in new[] { TimeOfDay.Day, TimeOfDay.Sunset, TimeOfDay.Night })
            foreach (var bait in new[] { Kit.Ragworm, Kit.Krill, Kit.Plump, Kit.Lure })
                foreach (var spec in new[] { false, true })
                {
                    var snap = new Snap { Main = 239, Spectral = 240, Time = t, Gp = 1000, CurrentBait = bait };
                    if (spec) snap.Spectralize(110);
                    var d = Kit.Engine().OnBite(snap.Build(), Tug.Strong, 15f, bait);
                    Assert.NotEqual(marlin, d.LikelyFish);
                    var anyListed = Kit.Db.FishAt(spec ? 240u : 239u).Any(f => Availability.Option(f, bait) != null);
                    if (anyListed && d.LikelyFish is { } id)
                        Assert.NotNull(Availability.Option(Kit.Db.Fish(id)!, bait));
                }
    }

    // ------------------------------------------------------------------ 8 stalled chase

    [Fact]
    public void Chase_with_requirements_met_but_no_intuition_is_given_up_after_two_casts()
    {
        var engine = Kit.Engine();
        var chovy = Kit.Id("Galadion Chovy");
        var snap = new Snap { Time = TimeOfDay.Day, CurrentBait = Kit.Krill, ZoneLeft = 400 };
        snap.Caught[chovy] = 3;   // requirements met, intuition never shows up
        var first = engine.NextAction(snap.Build());
        Assert.Contains("Drunkfish", first.Why);
        snap.CurrentBait = BaitAfter(first, snap.CurrentBait);
        // Asked every frame: a cast held back (or not yet seen in the game) doesn't count, only casts made do.
        for (var frame = 0; frame < 5; frame++) Assert.Contains("Drunkfish", engine.NextAction(snap.Build()).Why);
        var cast1 = engine.NextAction(snap.Build());
        Assert.IsType<Cast>(cast1);
        engine.Issued(cast1);
        var cast2 = engine.NextAction(snap.Build());
        Assert.Contains("Drunkfish", cast2.Why);
        engine.Issued(cast2);
        Assert.DoesNotContain("Drunkfish", engine.NextAction(snap.Build()).Why);
        // Another stop starts fresh.
        var other = new Snap { Main = 241, Spectral = 242, Time = TimeOfDay.Day, ZoneLeft = 400 };
        other.Caught[chovy] = 3;
        Assert.NotNull(engine.NextAction(other.Build()));
    }

    // ------------------------------------------------------------------ 9 identical cast tug

    [Fact]
    public void Identical_cast_only_trusts_the_last_fish_when_the_tug_matches()
    {
        var funnel = Kit.Id("Funnel Shark");   // ferocious
        var snap = new Snap { Time = TimeOfDay.Sunset, Gp = 800, CurrentBait = Kit.Plump, Last = funnel, IdenticalActive = true }.Spectralize(100);
        var ok = Kit.Engine().OnBite(snap.Build(), Tug.Ferocious, 2f, Kit.Plump);
        Assert.Equal(funnel, ok.LikelyFish);
        var odd = Kit.Engine().OnBite(snap.Build(), Tug.Weak, 2f, Kit.Plump);
        Assert.NotEqual(funnel, odd.LikelyFish);
    }

    // ------------------------------------------------------------------ 10 bonuses

    private static EvalContext Ctx(VoyageProgress? p, IReadOnlyList<Mission>? missions = null, bool spectral = false, float left = 300) =>
        new(237, TimeOfDay.Day, 1, spectral, false, Goal.Points, false, false, missions ?? Array.Empty<Mission>(), _ => false, p, left);

    private static IReadOnlyDictionary<uint, int> Counts(params (uint, int)[] c) => c.ToDictionary(x => x.Item1, x => x.Item2);

    private static FishInfo FishInCategory(uint cat) =>
        Kit.Db.AllFish.First(f => Kit.Db.BonusCategories(f.ItemId).Contains(cat) && !f.NeedsIntuition);

    [Theory]
    [InlineData(22u)]
    [InlineData(42u)]
    [InlineData(56u)]
    public void A_catch_towards_a_reachable_individual_bonus_is_worth_more_and_more_as_it_gets_close(uint cat)
    {
        var f = FishInCategory(cat);
        var target = BonusPlanner.Individual.First(x => x.Category == cat).Target;
        double Bonus(int have) => BonusPlanner.CatchBonus(Kit.Db, Ctx(new VoyageProgress(3000, Counts((cat, have)), 0, false, false)), f, 1);
        // About 18 such catches can be expected: 19 still needed is on the edge, 1 is all but sure.
        Assert.True(Bonus(target - 19) > 0);
        Assert.True(Bonus(target - 19) > Bonus(target - 1));
        Assert.Equal(0, Bonus(target));   // already reached
        Assert.Equal(0, BonusPlanner.CatchBonus(Kit.Db, Ctx(null), f, 1));   // unknown progress: nothing assumed
        // Not reachable in the time left: no value.
        Assert.Equal(0, BonusPlanner.CatchBonus(Kit.Db, Ctx(new VoyageProgress(0, Counts((cat, 0)), 0, false, false) { StopsAfterThis = 0 }, left: 20), f, 1));
        Assert.True(Bonus(target - 1) <= 1.5 * f.Points + 20);   // capped
    }

    [Fact]
    public void Rare_and_lifetime_catches_and_spectral_counts_have_bonus_value()
    {
        var blue = Kit.Db.AllFish.First(f => f.Legendary);
        var green = Kit.Db.AllFish.First(f => f.Stars == 4 && f.NeedsIntuition);
        Assert.True(BonusPlanner.CatchBonus(Kit.Db, Ctx(null), blue, 1) > 0);
        Assert.True(BonusPlanner.CatchBonus(Kit.Db, Ctx(null), green, 1) > 0);
        var done = new VoyageProgress(5000, Counts(), 0, true, true);
        Assert.Equal(0, BonusPlanner.CatchBonus(Kit.Db, Ctx(done), blue, 1));
        Assert.Equal(0, BonusPlanner.CatchBonus(Kit.Db, Ctx(done), green, 1));

        var plain = Kit.Db.AllFish.First(f => !f.Spectral && f.Stars == 1);
        var spectralFish = Kit.Db.AllFish.First(f => f.Spectral && !f.NeedsIntuition && !f.Legendary);
        var near = new VoyageProgress(3000, Counts(), 14, true, true);
        Assert.True(BonusPlanner.CatchBonus(Kit.Db, Ctx(near, spectral: true, left: 110), spectralFish, 1) > 0);
        Assert.Equal(0, BonusPlanner.CatchBonus(Kit.Db, Ctx(near, spectral: false), plain, 1));
    }

    [Fact]
    public void Missions_are_valued_by_the_real_multiplier()
    {
        var shark = Kit.Db.Fish(Kit.Id("Tarnished Shark"))!;
        Mission M(int target, int progress) => new(1, "Catch sharks", MissionKind.Category, Tug.Unknown, 0, new uint[] { 14 }, target, progress);
        var none = BonusPlanner.CatchBonus(Kit.Db, Ctx(null, new[] { M(5, 0) }), shark, 1);
        var close = BonusPlanner.CatchBonus(Kit.Db, Ctx(null, new[] { M(5, 4) }), shark, 1);
        Assert.True(close >= none && none > 0);
        // Two missions already done: the third is worth the larger step (x1.1 -> x1.2) than the first (x1.05).
        var third = BonusPlanner.CatchBonus(Kit.Db, Ctx(null, new[] { M(50, 0), M(1, 1), M(1, 1) }), shark, 1);
        var first = BonusPlanner.CatchBonus(Kit.Db, Ctx(null, new[] { M(50, 0) }), shark, 1);
        Assert.True(third >= first);
    }

    [Fact]
    public void Route_score_includes_the_expected_bonus_multiplier()
    {
        var stats = new RouteBonusStats();
        Assert.Equal(1.0, BonusPlanner.RouteMultiplier(stats, false), 6);
        stats.CategoryCatches[22] = 30;
        Assert.Equal(1.2, BonusPlanner.RouteMultiplier(stats, false), 6);
        stats.CategoryCatches[22] = 18.75;   // 75 % of the target: half way up the ramp
        Assert.Equal(1.1, BonusPlanner.RouteMultiplier(stats, false), 6);
        stats.BlueReachable = true;
        Assert.True(BonusPlanner.RouteMultiplier(stats, true) > BonusPlanner.RouteMultiplier(stats, false));

        // Real routes: the multiplier only ever raises scores, and scores differ from the bare EV sum.
        var game = RouteScorerTestsAccess.Game();
        foreach (var r in game.Routes.Values.Where(r => r.PrerequisiteQuest == 0))
            Assert.True(RouteScorer.Score(Goal.Points, new Voyage(0, r), Kit.Db, _ => false) > 0);
    }

    // ------------------------------------------------------------------ 11 hasBait everywhere

    [Fact]
    public void Has_bait_gates_the_score_including_blue_fish_reachability()
    {
        var game = RouteScorerTestsAccess.Game();
        var night = game.Routes.Values.First(r => r.PrerequisiteQuest == 0 &&
            r.Stops.Any(s => s.Time == TimeOfDay.Night && s.SpectralSpotId == 238));
        var v = new Voyage(0, night);
        Assert.Equal(0, RouteScorer.Score(Goal.Points, v, Kit.Db, _ => false, hasBait: _ => false));
        var all = RouteScorer.Score(Goal.Points, v, Kit.Db, _ => false, hasBait: _ => true);
        var ocean = RouteScorer.Score(Goal.Points, v, Kit.Db, _ => false, hasBait: FishingIds.IsOceanBait);
        // Sothis needs Glowworm: without it the blue bonus is gone.
        Assert.True(all >= ocean + RouteScorer.BlueFishBonus * 0.9, $"{all} vs {ocean}");
        var noGlow = RouteScorer.Score(Goal.Points, v, Kit.Db, _ => false, hasBait: b => b != Kit.Glowworm);
        Assert.True(all > noGlow);
    }

    [Fact]
    public void Intuition_is_chased_only_for_the_fish_whose_requirement_earned_it()
    {
        Snap Kugane(Dictionary<uint, int> earned) => new()
        {
            Goal = Goal.MissingFish, Main = 288, Spectral = 289, Time = TimeOfDay.Sunset, CurrentBait = Kit.Ragworm,
            Intuition = true, IntuitionLeft = 40, EarnedBy = earned,
        };
        // Two Shoshitsuki earn Glass Dragon's intuition (spectral only): no reason to go for Mizuhiki.
        var glass = Kit.Engine().NextAction(Kugane(new() { [Kit.Id("Shoshitsuki")] = 2, [Kit.Id("Silent Shark")] = 1 }).Build());
        Assert.DoesNotContain("Mizuhiki", glass.Why);
        // Two Silent Sharks earn Mizuhiki's.
        var mizuhiki = Kit.Engine().NextAction(Kugane(new() { [Kit.Id("Silent Shark")] = 2 }).Build());
        Assert.Contains("Mizuhiki", mizuhiki.Why);
    }

    private static Snap ShootingStarIntuition() => new Snap
    {
        Main = 243, Spectral = 244, Time = TimeOfDay.Day, CurrentBait = Kit.Ragworm,
        Intuition = true, IntuitionLeft = 50, EarnedBy = new() { [Kit.Id("Elder Dinichthys")] = 1 },
    }.MissingOnly("Shooting Star");

    [Fact]
    public void Intuition_lets_go_of_bites_that_cant_be_the_target()
    {
        var engine = Kit.Engine();
        var snap = ShootingStarIntuition();
        Assert.Contains("Shooting Star", engine.NextAction(snap.Build()).Why);
        // A ! at 8 s is Floefish or Tossed Dagger: Shooting Star is a !!! at 20-28 s.
        Assert.Equal(HookKind.LetGo, engine.OnBite(snap.Build(), Tug.Weak, 8f, Kit.Ragworm).Kind);
        Assert.Equal(HookKind.LetGo, engine.OnBite(snap.Build(), Tug.Ferocious, 6f, Kit.Ragworm).Kind);
        Assert.NotEqual(HookKind.LetGo, engine.OnBite(snap.Build(), Tug.Ferocious, 23f, Kit.Ragworm).Kind);
        // But a bite that may be a fish missing from the log is worth more than the seconds it costs the chase.
        var alsoMissing = ShootingStarIntuition();
        alsoMissing.Logged.Remove(Kit.Id("Floefish"));
        alsoMissing.Logged.Remove(Kit.Id("Tossed Dagger"));
        Assert.Equal(HookKind.Hook, engine.OnBite(alsoMissing.Build(), Tug.Weak, 8f, Kit.Ragworm).Kind);
    }

    [Fact]
    public void Intuition_surface_slaps_a_common_competitor()
    {
        var snap = ShootingStarIntuition();
        snap.Last = Kit.Id("Tossed Dagger");
        snap.CanSlap = true;
        var a = Kit.Engine().NextAction(snap.Build());
        Assert.Equal(4595u, Assert.IsType<UseFishingAction>(a).ActionId);
        // Not without the GP, and not without intuition.
        snap.Gp = 150;
        Assert.IsNotType<UseFishingAction>(Kit.Engine().NextAction(snap.Build()));
        snap.Gp = 950;
        snap.Intuition = false;
        snap.EarnedBy = null;
        Assert.IsNotType<UseFishingAction>(Kit.Engine().NextAction(snap.Build()));
    }

    [Fact]
    public void Identical_cast_repeats_an_intuition_requirement_still_short()
    {
        // Cieldalaes Geode needs three Metallic Boxfish (Ragworm): one landed, so repeat it.
        var boxfish = Kit.Id("Metallic Boxfish");
        Snap Geode(int have) => new Snap
        {
            Goal = Goal.MissingFish, Main = 245, Spectral = 246, Time = TimeOfDay.Day, CurrentBait = Kit.Ragworm,
            Last = boxfish, Caught = new() { [boxfish] = have }, CanIdentical = true,
        }.Spectralize(200);
        var a = Kit.Engine().NextAction(Geode(1).Build());
        Assert.Equal(Kit.IdenticalCast, Assert.IsType<UseFishingAction>(a).ActionId);
        Assert.Contains("Metallic Boxfish 1/3", a.Why);
        // Not once the requirement is met, not without the GP, and not when the setting is off.
        Assert.IsNotType<UseFishingAction>(Kit.Engine().NextAction(Geode(3).Build()));
        var poor = Geode(1);
        poor.Gp = 300;
        Assert.IsNotType<UseFishingAction>(Kit.Engine().NextAction(poor.Build()));
        Assert.IsNotType<UseFishingAction>(Kit.Engine(new StrategySettings { UseIdenticalCast = false }).NextAction(Geode(1).Build()));
    }

    [Fact]
    public void Surface_slap_is_not_asked_for_again_once_in_effect()
    {
        var snap = ShootingStarIntuition();
        snap.Last = Kit.Id("Tossed Dagger");
        snap.CanSlap = true;
        snap.Slapped = true;
        var a = Kit.Engine().NextAction(snap.Build());
        Assert.NotEqual(4595u, (a as UseFishingAction)?.ActionId);   // Chum may go on first: intuition is running
        Assert.Contains("Shooting Star", a.Why);
    }

    [Fact]
    public void A_green_fish_is_still_chased_when_its_intuition_comes_late_in_the_stop()
    {
        // Cieldalaes Geode (4 stars, Krill) is logged; its intuition came with 88 s of the stop left (voyage of 2026-12-12).
        var snap = new Snap
        {
            Goal = Goal.MissingFish, Main = 246, Spectral = 247, Time = TimeOfDay.Sunset, CurrentBait = Kit.Ragworm,
            ZoneLeft = 88, Intuition = true, IntuitionLeft = 55,
            EarnedBy = new() { [Kit.Id("Metallic Boxfish")] = 3 },
        };
        foreach (var f in Kit.Db.FishAt(246).Concat(Kit.Db.FishAt(247))) snap.Logged.Add(f.ItemId);
        Assert.Contains("Cieldalaes Geode", Kit.Engine().NextAction(snap.Build()).Why);
        Assert.Contains("Intuition active", Kit.Engine().NextAction(snap.Build()).Why);
    }

    [Fact]
    public void A_missing_intuition_fish_is_not_cast_for_in_the_last_seconds_of_its_intuition()
    {
        // Sabaton (missing; 2 Crimson Monkfish, Krill, bites at 14-19 s) with 3 s of its intuition left (12:00 voyage of 2026-12-13).
        var sabaton = Kit.Db.AllFish.First(f => f.Name == "Sabaton");
        Snap Make(float left) => new()
        {
            Goal = Goal.MissingFish, Main = sabaton.FishingSpotId, Spectral = sabaton.FishingSpotId + 1, Time = TimeOfDay.Night,
            CurrentBait = Kit.Krill, ZoneLeft = 300, Intuition = true, IntuitionLeft = left,
            EarnedBy = new() { [Kit.Id("Crimson Monkfish")] = 2 },
        };
        Assert.DoesNotContain("Sabaton", Kit.Engine().NextAction(Make(3).Build()).Why);
        Assert.Contains("Sabaton", Kit.Engine().NextAction(Make(30).Build()).Why);
    }

    [Fact]
    public void A_spectral_current_about_to_end_is_not_planned_with_the_whole_stop()
    {
        // Seafaring Toad needs three Beatific Visions then Pill Bug: not in the 10 s a current past its estimate is given.
        var snap = new Snap { Goal = Goal.MissingFish, Main = 248, Spectral = 249, Time = TimeOfDay.Day, ZoneLeft = 230 }
            .Spectralize(10).With(2587, 20);
        var toad = Kit.Id("Seafaring Toad");
        void LogAllBut(Snap x) { foreach (var f in Kit.Db.FishAt(249).Concat(Kit.Db.FishAt(248))) if (f.ItemId != toad) x.Logged.Add(f.ItemId); }
        LogAllBut(snap);
        Assert.DoesNotContain("Seafaring Toad", Kit.Engine().NextAction(snap.Build()).Why);
        var early = new Snap { Goal = Goal.MissingFish, Main = 248, Spectral = 249, Time = TimeOfDay.Day, ZoneLeft = 230 }
            .Spectralize(200).With(2587, 20);
        LogAllBut(early);
        Assert.Contains("Seafaring Toad", Kit.Engine().NextAction(early.Build()).Why);
    }
}

internal static class RouteScorerTestsAccess
{
    public static OceanGameSnapshot Game()
    {
        using var s = System.IO.File.OpenRead(System.IO.Path.Combine(AppContext.BaseDirectory, "game-ocean.json"));
        return OceanGameSnapshot.Load(s);
    }
}
