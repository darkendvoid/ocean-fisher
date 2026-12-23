using System.Linq;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>The five suggestions of the independent review of 0.1.33 (released in 0.1.35).</summary>
public class ReviewFiveTests
{
    // ------------------------------------------------------------------ chase time counts the intuition's length

    [Fact]
    public void A_short_intuition_gives_one_try_that_may_miss()
    {
        var toad = Kit.Db.AllFish.First(f => f.Name == "Seafaring Toad");   // 15 s intuition, bites at 9 s+
        var path = new CatchPath(new[] { new PathStep(false, 2587, toad, 0.6, 18) }, 30);
        var (chance, seconds) = TargetPlanner.IntuitionTry(path, toad, 1);
        Assert.Equal(0.6, chance, 2);
        // The cast lands it (0.6 of the time, 18 s) or gets another fish, let go (13 s).
        Assert.Equal(0.6 * 18 + 0.4 * TargetPlanner.IntuitionMissSeconds, seconds, 1);
        // A long (or unknown) intuition: as many casts as it takes.
        var bareface = Kit.Db.AllFish.First(f => f.Name == "Bareface");     // 60 s intuition
        // Its bite (9 s+ on Pill Bug) must come before the 60 s end: casts that miss take 13 s, so 4 of them.
        Assert.Equal(1 - System.Math.Pow(0.4, 4), TargetPlanner.IntuitionTry(path, bareface, 1).Chance, 3);
    }

    [Fact]
    public void The_fish_in_hand_that_earned_the_intuition_is_the_try_for_akupara()
    {
        var akupara = Kit.Db.AllFish.First(f => f.Name == "Akupara");
        var rooster = Kit.Db.AllFish.First(f => f.Name == "Cieldalaes Roosterfish");
        var pen = Kit.Db.AllFish.First(f => f.Name == "Captain's Pen");
        var path = new CatchPath(new[]
        {
            new PathStep(false, Kit.Krill, pen, 0.3, 15), new PathStep(true, pen.ItemId, rooster, 0.8, 10),
            new PathStep(true, rooster.ItemId, akupara, 0.9, 14),
        }, 80);
        var (chance, seconds) = TargetPlanner.IntuitionTry(path, akupara, 0.5);
        Assert.Equal(0.45, chance, 2);   // the Roosterfish must be moochable (large, or Mooch II), then Akupara bite
        Assert.Equal(14, seconds, 1);
    }

    [Fact]
    public void Points_mode_skips_a_blue_fish_whose_one_try_is_not_worth_the_triple_hooks()
    {
        var toad = Kit.Id("Seafaring Toad");
        Snap Make(Goal g)
        {
            var snap = new Snap { Goal = g, Main = 248, Spectral = 249, Time = TimeOfDay.Day, ZoneLeft = 230 }
                .Spectralize(180).With(2587, 20);
            foreach (var f in Kit.Db.FishAt(249).Concat(Kit.Db.FishAt(248))) if (f.ItemId != toad) snap.Logged.Add(f.ItemId);
            return snap;
        }
        Assert.DoesNotContain("Seafaring Toad", Kit.Engine().NextAction(Make(Goal.Points).Build()).Why);
        var missing = Kit.Engine().NextAction(Make(Goal.MissingFish).Build()).Why;
        Assert.Contains("Seafaring Toad", missing);
        Assert.Contains("it bites in one intuition", missing);
    }

    // ------------------------------------------------------------------ intuition left must cover the chain

    [Fact]
    public void A_mooch_chain_is_not_started_with_too_little_intuition_left_for_its_last_cast()
    {
        Snap Make(float left) => new Snap
        {
            Goal = Goal.Points, Main = 288, Spectral = 289, Time = TimeOfDay.Night, CurrentBait = Kit.Krill,
            Intuition = true, IntuitionLeft = left, EarnedBy = new() { [Kit.Id("Shoshitsuki")] = 2 },
        }.Spectralize(100);
        Assert.DoesNotContain("Glass Dragon", Kit.Engine().NextAction(Make(6).Build()).Why);
        Assert.Contains("Glass Dragon", Kit.Engine().NextAction(Make(40).Build()).Why);
    }

    [Fact]
    public void A_fish_of_the_current_is_not_cast_for_when_the_current_ends_before_it_can_bite()
    {
        // Glass Dragon (Krill > Snapping Koban > mooch) cast for with 2 s of current left and 40 s of intuition
        // (16:00 voyage of 2026-12-13): it lives only in the current, so the current must last for it too.
        Snap Make(float current) => new Snap
        {
            Goal = Goal.Points, Main = 288, Spectral = 289, Time = TimeOfDay.Night, CurrentBait = Kit.Krill,
            Intuition = true, IntuitionLeft = 40, EarnedBy = new() { [Kit.Id("Shoshitsuki")] = 2 },
        }.Spectralize(current);
        Assert.DoesNotContain("Glass Dragon", Kit.Engine().NextAction(Make(3).Build()).Why);
        Assert.Contains("Glass Dragon", Kit.Engine().NextAction(Make(40).Build()).Why);
    }

    [Fact]
    public void A_cast_is_made_only_if_the_fish_can_bite_before_its_intuition_ends()
    {
        // Sabaton bites at 14-19 s on Krill: when its intuition ends the fish swims away, line out or not.
        var sabaton = Kit.Db.AllFish.First(f => f.Name == "Sabaton");
        Snap Make(float left) => new()
        {
            Goal = Goal.MissingFish, Main = sabaton.FishingSpotId, Spectral = sabaton.FishingSpotId + 1, Time = TimeOfDay.Night,
            CurrentBait = Kit.Krill, ZoneLeft = 300, Intuition = true, IntuitionLeft = left,
            EarnedBy = new() { [Kit.Id("Crimson Monkfish")] = 2 },
        };
        var noChum = Kit.Engine(new StrategySettings { UseChum = false });
        Assert.DoesNotContain("Sabaton", noChum.NextAction(Make(12).Build()).Why);
        Assert.Contains("Sabaton", noChum.NextAction(Make(16).Build()).Why);
        // Under Chum it bites at 0.6 of that (8.4-11.4 s): 12 s is enough, 8 s isn't.
        Assert.Contains("Chum: Sabaton", Kit.Engine().NextAction(Make(12).Build()).Why);
        Assert.DoesNotContain("Sabaton", Kit.Engine().NextAction(Make(8).Build()).Why);
    }

    [Fact]
    public void A_bite_on_the_targets_own_cast_is_hooked_however_little_intuition_is_left()
    {
        var snap = new Snap
        {
            Goal = Goal.Points, Main = 288, Spectral = 289, Time = TimeOfDay.Night, CurrentBait = Kit.Krill,
            Intuition = true, IntuitionLeft = 1, EarnedBy = new() { [Kit.Id("Shoshitsuki")] = 2 },
        }.Spectralize(100);
        var dragon = Kit.Db.AllFish.First(f => f.Name == "Glass Dragon");
        var koban = Kit.Id("Snapping Koban");
        var w = dragon.Mooches.First(o => o.BaitId == koban).Bite;
        var hook = Kit.Engine().OnBite(snap.Build(), dragon.Tug, w == null ? 10f : (float)w.Min + 0.5f, koban);
        Assert.Equal(HookKind.Hook, hook.Kind);
        Assert.Contains("Glass Dragon", hook.Why);
    }

    // ------------------------------------------------------------------ GP reserve once the stop's current is over

    [Fact]
    public void No_gp_is_kept_for_a_triple_hook_once_the_stops_current_is_over()
    {
        var snap = new Snap { Gp = 800, MaxGp = 1000, ZoneLeft = 200 };
        Assert.Equal(FishingIds.TripleHookGp, GpPlanner.Reserve(snap.Build(), new StrategySettings()));
        snap.SpectralDone = true;
        Assert.Equal(0, GpPlanner.Reserve(snap.Build(), new StrategySettings()));
        Assert.True(GpPlanner.CanDoubleHook(snap.Build(), new StrategySettings()));
    }

    // ------------------------------------------------------------------ the last requirement fish can be triple hooked

    [Fact]
    public void The_last_fish_an_intuition_needs_is_triple_hooked_in_a_current()
    {
        var claw = Kit.Db.AllFish.First(f => f.Name == "Hells' Claw");
        var squid = Kit.Db.AllFish.First(f => f.Name == "Flying Squid");
        HookDecision Bite(int squidHave)
        {
            var snap = new Snap
            {
                Goal = Goal.MissingFish, Main = 290, Spectral = 291, Time = TimeOfDay.Sunset, Gp = 1100, MaxGp = 1200, ZoneLeft = 300,   // 700 and the 400 a missing fish's try keeps
                CurrentBait = Kit.Plump,
            }.Spectralize(150).With(27590, 20);
            foreach (var f in Kit.Db.FishAt(291).Concat(Kit.Db.FishAt(290))) if (f.ItemId != claw.ItemId) snap.Logged.Add(f.ItemId);
            foreach (var r in claw.Intuition) snap.Caught[r.ItemId] = r.ItemId == squid.ItemId ? squidHave : r.Count;
            var e = Kit.Engine();
            var a = e.NextAction(snap.Build());
            Assert.Contains("Hells' Claw", a.Why);
            var bait = a is ChangeBait cb ? cb.BaitId : snap.CurrentBait;
            snap.CurrentBait = bait;
            var win = squid.Baits.First(b => b.BaitId == bait).Bite!;
            return e.OnBite(snap.Build(), squid.Tug, (win.Min + (win.Max ?? win.Min)) / 2f, bait);
        }
        var need = claw.Intuition.First(r => r.ItemId == squid.ItemId).Count;
        var last = Bite(need - 1);
        Assert.Equal(HookKind.TripleHook, last.Kind);
        Assert.Contains($"that is the last {squid.Name} Hells' Claw needs", last.Why);
        if (need > 1) Assert.Equal(HookKind.Hook, Bite(need - 2).Kind);
    }

    // ------------------------------------------------------------------ mooch by the catch's size

    [Fact]
    public void An_average_catch_not_cast_under_makeshift_is_not_mooched_with_mooch()
    {
        var louse = Kit.Id("Hi-aetherlouse");
        var snap = new Snap { Main = 237, Spectral = 238, Time = TimeOfDay.Sunset, Last = louse, CanMooch = true, LastLarge = false, MoochIIReady = false };
        Assert.False(MoochPlanner.CanMoochLast(snap.Build()));
        snap.LastUnderMakeshift = true;
        Assert.True(MoochPlanner.CanMoochLast(snap.Build()));
        snap.LastUnderMakeshift = false;
        snap.LastLarge = true;
        Assert.True(MoochPlanner.CanMoochLast(snap.Build()));
        snap.LastLarge = null;   // size unknown: the game's flag decides
        Assert.True(MoochPlanner.CanMoochLast(snap.Build()));
    }
}
