using System.Linq;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>A blue fish reached through a mooch chain, with its intuition up (independent review of 0.1.33).</summary>
public class MoochChainIntuitionTests
{
    private static Snap Up(uint main, TimeOfDay t, string req, int n, string? last = null) => new Snap
    {
        Goal = Goal.Points, Main = main, Spectral = main + 1, Time = t, CurrentBait = Kit.Krill,
        Intuition = true, IntuitionLeft = 40, EarnedBy = new() { [Kit.Id(req)] = n },
        Last = Kit.Id(last ?? req),
    }.Spectralize(100);

    [Theory]
    [InlineData(288u, TimeOfDay.Night, "Shoshitsuki", 2, "Glass Dragon", "Snapping Koban")]
    [InlineData(250u, TimeOfDay.Sunset, "Trollfish", 1, "Placodus", "Rothlyt Mussel")]
    [InlineData(334u, TimeOfDay.Sunset, "Cieldalaes Roosterfish", 2, "Akupara", "Captain's Pen")]
    public void The_fish_to_mooch_is_hooked_not_let_go(uint main, TimeOfDay t, string req, int n, string target, string source)
    {
        var snap = Up(main, t, req, n);
        var e = Kit.Engine();
        var a = e.NextAction(snap.Build());
        Assert.Contains(target, a.Why);
        var bait = a is ChangeBait cb ? cb.BaitId : Kit.Krill;
        var src = Kit.Db.Fish(Kit.Id(source))!;
        var win = src.Baits.First(b => b.BaitId == bait).Bite;
        var at = win == null ? 5f : (win.Min + (win.Max ?? win.Min + 2)) / 2f;
        snap.CurrentBait = bait;
        var hook = e.OnBite(snap.Build(), src.Tug, at, bait);
        Assert.Equal(HookKind.Hook, hook.Kind);
        Assert.Equal(src.ItemId, hook.LikelyFish);
    }

    [Fact]
    public void A_bite_on_a_mooch_in_the_middle_of_the_chain_is_hooked()
    {
        // Akupara: Captain's Pen just mooched; a !! at 3.5 s is the Cieldalaes Roosterfish to mooch next.
        var snap = Up(334, TimeOfDay.Sunset, "Cieldalaes Roosterfish", 2, "Captain's Pen");
        snap.IntuitionLeft = 12;
        var hook = Kit.Engine().OnBite(snap.Build(), Tug.Strong, 3.5f, Kit.Id("Captain's Pen"));
        Assert.Equal(HookKind.Hook, hook.Kind);
    }

    [Fact]
    public void A_bite_that_is_neither_the_target_nor_a_step_is_still_let_go()
    {
        var snap = Up(288, TimeOfDay.Night, "Shoshitsuki", 2);
        var e = Kit.Engine();
        var a = e.NextAction(snap.Build());
        var bait = a is ChangeBait cb ? cb.BaitId : Kit.Krill;
        snap.CurrentBait = bait;
        // A weak bite: neither Snapping Koban (!!) nor Glass Dragon (!!!).
        Assert.Equal(HookKind.LetGo, e.OnBite(snap.Build(), Tug.Weak, 5f, bait).Kind);
    }

    [Fact]
    public void The_fish_to_mooch_is_not_surface_slapped()
    {
        // A Snapping Koban landed that can't be mooched (average-sized, Mooch II on recast): fish another, don't slap it.
        var snap = Up(288, TimeOfDay.Night, "Shoshitsuki", 2, "Snapping Koban");
        snap.CanSlap = true;
        var a = Kit.Engine().NextAction(snap.Build());
        Assert.False(a is UseFishingAction { ActionId: 4595 }, a.Why);
    }
}
