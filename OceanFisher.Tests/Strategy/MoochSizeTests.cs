using System.Linq;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// Mooch takes large-sized fish only, Mooch II average-sized ones (3-minute recast), and Makeshift Bait (5 Angler's
/// Art) lets Mooch take average-sized fish caught on a cast started while it is up.
/// </summary>
public class MoochSizeTests
{
    // Little Leviathan (4 stars, spot 239) needs 1 Gladius, which is only mooched from Ghoul Barracuda.
    private static Snap Leviathan() => new() { Main = 239, Spectral = 240, ZoneLeft = 300, Gp = 500, MaxGp = 1000 };

    [Fact]
    public void Makeshift_bait_goes_up_before_casting_for_a_fish_to_mooch_when_mooch_ii_is_recharging()
    {
        var a = Kit.Engine().NextAction(new Snap
        {
            Main = 239, Spectral = 240, ZoneLeft = 300, Gp = 500, MaxGp = 1000, Stacks = 5, MoochIIReady = false,
        }.Build());
        var use = Assert.IsType<UseFishingAction>(a);
        Assert.Equal(Kit.Makeshift, use.ActionId);
        Assert.Contains("Ghoul Barracuda", use.Why);
        Assert.Contains("Little Leviathan", use.Why);
    }

    [Fact]
    public void No_makeshift_bait_for_a_chase_too_short_of_time_to_last_until_the_fish_to_mooch_bites()
    {
        // Close to the chase's time limit it is still planned, but dropped before a Ghoul Barracuda is likely to bite:
        // Makeshift Bait then goes to waste (2026-12-13, 00:04). Somewhere between "plenty" and "no chase" lies a band
        // where the chase is on but Makeshift Bait is held back.
        var held = 0;
        for (var left = 300f; left >= 60; left -= 5)
        {
            var chasing = Kit.Engine().NextAction(new Snap
            {
                Main = 239, Spectral = 240, ZoneLeft = left, Gp = 1000, MaxGp = 1000, Stacks = 5, MoochIIReady = false, MakeshiftActive = true,
            }.Build());
            var a = Kit.Engine().NextAction(new Snap
            {
                Main = 239, Spectral = 240, ZoneLeft = left, Gp = 1000, MaxGp = 1000, Stacks = 5, MoochIIReady = false,
            }.Build());
            var makeshift = a is UseFishingAction { ActionId: Kit.Makeshift };
            if (!chasing.Why.Contains("Little Leviathan")) Assert.False(makeshift, $"{left} s: {a.Why}");
            else if (!makeshift) held++;
        }
        Assert.True(held > 0, "Makeshift Bait was used at every time left the chase was planned for");
        // About one Ghoul Barracuda's expected time (a minute) of slack is needed, not more.
        Assert.InRange(held * 5, 30, 120);
    }

    [Fact]
    public void No_makeshift_bait_when_mooch_ii_covers_the_one_mooch_or_it_is_already_up()
    {
        var s = Leviathan();
        s.Stacks = 5;
        s.Gp = 1000;
        var ready = Kit.Engine().NextAction(s.Build());
        Assert.False(ready is UseFishingAction { ActionId: Kit.Makeshift }, ready.Why);

        var up = Leviathan();
        up.Stacks = 5;
        up.Gp = 1000;
        up.MoochIIReady = false;
        up.MakeshiftActive = true;
        var active = Kit.Engine().NextAction(up.Build());
        Assert.False(active is UseFishingAction { ActionId: Kit.Makeshift }, active.Why);
        Assert.Contains("Ghoul Barracuda", active.Why + Kit.Engine().Describe(up.Build()));
    }

    [Fact]
    public void Thaliaks_favor_leaves_five_stacks_while_a_chase_will_need_makeshift_bait()
    {
        var held = Leviathan();
        held.Stacks = 4;
        held.MoochIIReady = false;
        var a = Kit.Engine().NextAction(held.Build());
        Assert.False(a is UseFishingAction { ActionId: Kit.Thaliak }, a.Why);

        // With Mooch II ready there is nothing to keep them for.
        var free = Leviathan();
        free.Stacks = 4;
        var b = Kit.Engine().NextAction(free.Build());
        Assert.True(b is UseFishingAction { ActionId: Kit.Thaliak }, b.Why);

        // Mooch II only short of GP: Thaliak's Favor pays for it.
        var poor = Leviathan();
        poor.Stacks = 5;
        poor.Gp = 60;
        var p = Kit.Engine().NextAction(poor.Build());
        Assert.True(p is UseFishingAction { ActionId: Kit.Thaliak }, p.Why);

        // Eight stacks: Thaliak's Favor may still take three.
        var plenty = Leviathan();
        plenty.Stacks = 8;
        plenty.MoochIIReady = false;
        var c = Kit.Engine().NextAction(plenty.Build());
        Assert.True(c is UseFishingAction { ActionId: Kit.Thaliak }, c.Why);
    }

    [Fact]
    public void An_average_sized_catch_is_not_mooched_while_mooch_ii_recharges()
    {
        var barracuda = Kit.Id("Ghoul Barracuda");
        var s = Leviathan();
        s.Last = barracuda;
        s.CanMooch = false;   // average-sized: Mooch won't take it
        s.CanMooch2 = true;   // the game's Mooch II flag ignores the recast
        s.MoochIIReady = false;
        var a = Kit.Engine().NextAction(s.Build());
        Assert.IsNotType<Mooch>(a);

        s.MoochIIReady = true;
        var m = Assert.IsType<Mooch>(Kit.Engine().NextAction(s.Build()));
        Assert.True(m.UseMoochII);
        Assert.Contains("Mooch II", m.Why);
    }

    [Fact]
    public void A_large_catch_or_one_made_under_makeshift_bait_is_mooched_with_mooch()
    {
        var s = Leviathan();
        s.Last = Kit.Id("Ghoul Barracuda");
        s.CanMooch = true;
        s.MoochIIReady = false;
        var m = Assert.IsType<Mooch>(Kit.Engine().NextAction(s.Build()));
        Assert.False(m.UseMoochII);
        Assert.Contains("Gladius", m.Why);
    }

    [Fact]
    public void Without_mooch_ii_or_makeshift_bait_a_mooch_chain_is_planned_as_twice_as_slow()
    {
        var fast = Leviathan();
        fast.Stacks = 0;
        var slow = Leviathan();
        slow.Stacks = 0;
        slow.MoochIIReady = false;
        double About(Snap x)
        {
            var why = Kit.Engine().NextAction(x.Build()).Why;
            var i = why.IndexOf("about ");
            return i < 0 ? double.NaN : double.Parse(new string(why.Skip(i + 6).TakeWhile(char.IsDigit).ToArray()));
        }
        var f = About(fast);
        var sl = About(slow);
        Assert.False(double.IsNaN(f));
        Assert.True(double.IsNaN(sl) || sl > f, $"{f} vs {sl}");
    }

    [Fact]
    public void Points_play_spends_spare_stacks_on_makeshift_bait_when_the_bait_brings_fish_worth_mooching()
    {
        // Spectral current of the Cieldalaes stop: Captain's Pen off Plump Worm is worth mooching for Roosterfish.
        var st = new StrategySettings { ChaseBlueFishInPointsMode = false };
        Snap S(int stacks) => new Snap { Main = 334, Spectral = 335, Time = TimeOfDay.Night, Stacks = stacks, Gp = 1000, MaxGp = 1000 }.Only(Kit.Plump).Spectralize();
        var spare = Kit.Engine(st).NextAction(S(8).Build());
        Assert.True(spare is UseFishingAction { ActionId: Kit.Makeshift }, spare.GetType().Name + ": " + spare.Why);
        var few = Kit.Engine(st).NextAction(S(7).Build());
        Assert.False(few is UseFishingAction { ActionId: Kit.Makeshift }, few.Why);
        var off = Kit.Engine(st with { UseMakeshiftBait = false }).NextAction(S(10).Build());
        Assert.False(off is UseFishingAction { ActionId: Kit.Makeshift }, off.Why);
    }

    [Fact]
    public void Makeshift_bait_for_a_missing_fish_to_mooch_in_a_current_shorter_than_its_expected_catch_time()
    {
        // Roguesaurus (missing, spectral, mooched off Hi-aetherlouse): ~128 s per catch, 118 s of current (14:00 voyage
        // of 2026-12-13). The plan stays while the current lasts, so Makeshift Bait is worth it with Mooch II recharging.
        var rogue = Kit.Db.AllFish.First(f => f.Name == "Roguesaurus");
        Snap Make(float left)
        {
            var snap = new Snap { Goal = Goal.MissingFish, Main = rogue.FishingSpotId - 1, Spectral = rogue.FishingSpotId, Time = TimeOfDay.Sunset,
                Stacks = 5, MoochIIReady = false, CurrentBait = Kit.Ragworm, ZoneLeft = 380 }.Spectralize(left);
            foreach (var f in Kit.Db.FishAt(rogue.FishingSpotId).Concat(Kit.Db.FishAt(rogue.FishingSpotId - 1)))
                if (f.ItemId != rogue.ItemId) snap.Logged.Add(f.ItemId);
            return snap;
        }
        Assert.Contains("Makeshift Bait", Kit.Engine().NextAction(Make(118).Build()).Why);
        Assert.DoesNotContain("Makeshift Bait", Kit.Engine().NextAction(Make(12).Build()).Why);   // too late for even one try
    }
}
