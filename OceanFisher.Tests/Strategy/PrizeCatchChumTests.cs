using System.Linq;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>Prize Catch as the mooch fallback when Makeshift Bait is short of Angler's Art, and Chum.</summary>
public class PrizeCatchChumTests
{
    private const uint Chum = 4104, PrizeCatch = 26806, Makeshift = 26805;

    private static FishInfo Fish(string name) => Kit.Db.AllFish.First(f => f.Name == name);

    /// <summary>
    /// Mizuhiki chase at Kugane Coast (night), one Silent Shark of two, Mooch II recharging (16:00 voyage of
    /// 2026-12-13: the second Leopard Prawn came out average-sized with 3 Angler's Art, and couldn't be mooched).
    /// </summary>
    private static Snap Mizuhiki(int stacks, int gp = 900)
    {
        var miz = Fish("Mizuhiki");
        var snap = new Snap
        {
            Goal = Goal.MissingFish, Main = miz.FishingSpotId, Spectral = miz.FishingSpotId + 1, Time = TimeOfDay.Night,
            Stacks = stacks, Gp = gp, MoochIIReady = false, CurrentBait = Kit.Ragworm, ZoneLeft = 381,
            Last = Kit.Id("Silent Shark"), LastLarge = false,
        };
        snap.Caught[Kit.Id("Silent Shark")] = 1;
        foreach (var f in Kit.Db.FishAt(miz.FishingSpotId).Concat(Kit.Db.FishAt(miz.FishingSpotId + 1)))
            if (f.ItemId != miz.ItemId) snap.Logged.Add(f.ItemId);
        return snap;
    }

    private static uint? ActionOf(FishingAction a) => (a as UseFishingAction)?.ActionId;

    [Fact]
    public void Prize_catch_when_makeshift_bait_is_short_of_anglers_art()
    {
        var e = Kit.Engine();
        Assert.Equal(PrizeCatch, ActionOf(e.NextAction(Mizuhiki(3).Build())));
        Assert.Contains("Leopard Prawn", e.NextAction(Mizuhiki(3).Build()).Why);
        // Makeshift Bait first when the stacks are there (it costs no GP).
        Assert.Equal(Makeshift, ActionOf(e.NextAction(Mizuhiki(5).Build())));
        // Not without the GP, not when switched off, and not again once it is up: then the cast.
        Assert.NotEqual(PrizeCatch, ActionOf(e.NextAction(Mizuhiki(3, gp: 150).Build())));
        Assert.NotEqual(PrizeCatch, ActionOf(Kit.Engine(new StrategySettings { UsePrizeCatch = false }).NextAction(Mizuhiki(3).Build())));
        var up = Mizuhiki(3);
        up.PrizeActive = true;
        Assert.IsType<Cast>(e.NextAction(up.Build()));
    }

    [Fact]
    public void Prize_catch_keeps_the_triple_hook_reserve_except_for_a_missing_fish()
    {
        // 850 GP: 200 for Prize Catch leaves 650, under the 700 kept for a Triple Hook in a current still to come.
        var missing = Mizuhiki(3, gp: 850);
        Assert.Equal(PrizeCatch, ActionOf(Kit.Engine().NextAction(missing.Build())));
        var logged = Mizuhiki(3, gp: 850);
        logged.Goal = Goal.Points;
        logged.Logged.Add(Kit.Id("Mizuhiki"));
        Assert.NotEqual(PrizeCatch, ActionOf(Kit.Engine().NextAction(logged.Build())));
    }

    [Fact]
    public void Under_prize_catch_a_bite_that_cant_be_the_fish_to_mooch_is_let_go()
    {
        var prawn = Fish("Leopard Prawn");
        var miz = Fish("Mizuhiki");
        var snap = Mizuhiki(3);
        snap.PrizeActive = true;
        var other = new[] { Tug.Weak, Tug.Strong, Tug.Ferocious }.First(t => t != prawn.Tug && t != miz.Tug);
        var win = prawn.Baits.First(b => b.BaitId == Kit.Ragworm).Bite!;
        var at = (win.Min + (win.Max ?? win.Min + 2)) / 2f;
        Assert.Equal(HookKind.LetGo, Kit.Engine().OnBite(snap.Build(), other, at, Kit.Ragworm).Kind);
        Assert.Equal(HookKind.Hook, Kit.Engine().OnBite(snap.Build(), prawn.Tug, at, Kit.Ragworm).Kind);
        // Without Prize Catch up, the same bite is not let go.
        snap.PrizeActive = false;
        Assert.NotEqual(HookKind.LetGo, Kit.Engine().OnBite(snap.Build(), other, at, Kit.Ragworm).Kind);
    }

    [Fact]
    public void Chum_when_gp_is_full_keeping_the_triple_hook_reserve()
    {
        Snap Points(int gp, int max, bool spectral) =>
            spectral ? new Snap { Gp = gp, MaxGp = max, CurrentBait = Kit.Plump }.Spectralize(100)
                     : new Snap { Gp = gp, MaxGp = max, CurrentBait = Kit.Plump, ZoneLeft = 300 };
        var e = Kit.Engine();
        // Find the bait the engine casts here, and stand on it.
        Snap On(Snap s) { var a = e.NextAction(s.Build()); if (a is ChangeBait cb) s.CurrentBait = cb.BaitId; return s; }
        Assert.Equal(Chum, ActionOf(e.NextAction(On(Points(1000, 1000, false)).Build())));
        // In a current Prize Catch comes first (it keeps the Triple Hook's 700); without it, Chum.
        Assert.Equal(PrizeCatch, ActionOf(e.NextAction(On(Points(1000, 1000, true)).Build())));
        Assert.Equal(Chum, ActionOf(Kit.Engine(new StrategySettings { UsePrizeCatch = false }).NextAction(On(Points(1000, 1000, true)).Build())));
        // Not when GP has room to regenerate into, nor when 100 GP would break the 700 kept for a Triple Hook.
        Assert.NotEqual(Chum, ActionOf(e.NextAction(On(Points(900, 1000, false)).Build())));
        Assert.NotEqual(Chum, ActionOf(e.NextAction(On(Points(750, 750, false)).Build())));
        Assert.NotEqual(Chum, ActionOf(e.NextAction(On(Points(750, 750, true)).Build())));
        Assert.NotEqual(Chum, ActionOf(Kit.Engine(new StrategySettings { UseChum = false }).NextAction(On(Points(1000, 1000, false)).Build())));
        // Once it is up, the cast.
        var up = On(Points(1000, 1000, false));
        up.ChumActive = true;
        Assert.IsType<Cast>(e.NextAction(up.Build()));
    }

    [Fact]
    public void Chum_never_comes_before_a_bait_change_or_a_mooch()
    {
        // Wrong bait on: the bait change comes first (Chum then goes on just before the cast).
        var s = new Snap { Gp = 1000, MaxGp = 1000, CurrentBait = 0, ZoneLeft = 300 };
        Assert.IsType<ChangeBait>(Kit.Engine().NextAction(s.Build()));
        // A mooch towards the target is made as it is: Chum would cancel it.
        var miz = Mizuhiki(3, gp: 1000);
        miz.MaxGp = 1000;
        miz.Last = Kit.Id("Leopard Prawn");
        miz.LastLarge = true;
        miz.CanMooch = true;
        Assert.IsType<Mooch>(Kit.Engine().NextAction(miz.Build()));
    }

    [Fact]
    public void Chum_before_a_cast_for_an_intuition_fish_keeping_gp_for_surface_slap()
    {
        var sabaton = Fish("Sabaton");
        Snap Make(int gp) => new()
        {
            Goal = Goal.MissingFish, Main = sabaton.FishingSpotId, Spectral = sabaton.FishingSpotId + 1, Time = TimeOfDay.Night,
            CurrentBait = Kit.Krill, ZoneLeft = 300, Intuition = true, IntuitionLeft = 40, Gp = gp,
            EarnedBy = new() { [Kit.Id("Crimson Monkfish")] = 2 },
        };
        var a = Kit.Engine().NextAction(Make(300).Build());
        Assert.Equal(Chum, ActionOf(a));
        Assert.Contains("Sabaton", a.Why);
        // 250 GP with a fish to slap: Chum would leave under 200 for Surface Slap.
        var slappable = Make(250);
        slappable.Last = Kit.Id("Rhotano Wahoo");
        slappable.CanSlap = true;
        var b = Kit.Engine().NextAction(slappable.Build());
        Assert.NotEqual(Chum, ActionOf(b));
        // 150 GP and nothing to slap (the 02:00 voyage of 2026-12-15, after an Identical Cast): Chum all the same.
        var c = Kit.Engine().NextAction(Make(150).Build());
        Assert.Equal(Chum, ActionOf(c));
        Assert.Contains("Sabaton", c.Why);
    }
}
