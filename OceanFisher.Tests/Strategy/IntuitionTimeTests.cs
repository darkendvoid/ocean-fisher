using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// 04:00 voyage of 2026-12-17, Open Bloodbrine Sea's current: Seafaring Toad (Pill Bug, a !!! at 9 s or later) has a
/// 15 s intuition. With too little of it left for the toad to bite, a cast for it and a let-go for it are wasted.
/// </summary>
public class IntuitionTimeTests
{
    private const uint PillBug = 2587;

    private static Snap Toad(float left, int gp = 400) => new Snap
    {
        Main = 248, Spectral = 249, Time = TimeOfDay.Day, Goal = Goal.MissingFish, Gp = gp, MaxGp = 1032,
        CurrentBait = Kit.Krill, Intuition = true, IntuitionLeft = left,
        EarnedBy = new() { [Kit.Id("Beatific Vision")] = 5 }, Last = Kit.Id("Beatific Vision"),
    }.Spectralize(150).With(PillBug, 20).MissingOnly("Seafaring Toad");

    private static bool ForPillBug(FishingAction a) => a is ChangeBait { BaitId: PillBug };

    [Fact]
    public void Pill_bug_goes_on_while_the_toad_can_still_bite()
    {
        Assert.True(ForPillBug(Kit.Engine().NextAction(Toad(13).Build())));
    }

    [Fact]
    public void No_cast_for_the_toad_once_its_earliest_bite_is_past_the_intuition()
    {
        // 6 s left: even under Chum the toad bites at 5.7 s at the earliest, plus a second to cast.
        Assert.False(ForPillBug(Kit.Engine().NextAction(Toad(6).Build())));
        Assert.False(ForPillBug(Kit.Engine().NextAction(Toad(2).Build())));
    }

    [Fact]
    public void A_wrong_bite_is_let_go_only_while_a_recast_can_still_bring_the_toad()
    {
        var early = Toad(13);
        early.CurrentBait = PillBug;
        Assert.Equal(HookKind.LetGo, Kit.Engine().OnBite(early.Build(), Tug.Ferocious, 4, PillBug).Kind);
        // 04:18:07: a Ticinepomis let go with about 3 s of the intuition left.
        var late = Toad(3);
        late.CurrentBait = PillBug;
        Assert.NotEqual(HookKind.LetGo, Kit.Engine().OnBite(late.Build(), Tug.Ferocious, 4, PillBug).Kind);
    }

    [Fact]
    public void A_logged_bite_is_landed_once_the_intuition_is_too_short_for_the_toad()
    {
        // 16:19:08 of 2026-12-17 (Stonescale, the same 15 s intuition): a !! let go with 6 s left. After the let-go and
        // a Chum, 8 s leaves 5 s, short of the toad's 5.7 s chummed bite plus a second to cast.
        var late = Toad(8);
        late.CurrentBait = PillBug;
        Assert.Equal(HookKind.Hook, Kit.Engine().OnBite(late.Build(), Tug.Strong, 4, PillBug).Kind);
    }

    [Fact]
    public void A_cast_waiting_for_chum_counts_the_second_chum_takes()
    {
        // Under Chum the toad bites at 5.7 s at the earliest, plus a second to cast and one to use Chum: 7.7 s.
        Assert.False(ForPillBug(Kit.Engine().NextAction(Toad(7.2f).Build())));
        Assert.True(ForPillBug(Kit.Engine().NextAction(Toad(8.5f).Build())));
    }
    [Fact]
    public void Thaliaks_favor_waits_while_the_intuition_has_the_gp_its_cast_needs()
    {
        // 10:19 of 2026-12-20 (Stonescale): three Thaliak's Favors in a row took 3.5 s of the 15 s intuition.
        static bool Thaliak(FishingAction a) => a is UseFishingAction { ActionId: Kit.Thaliak };
        var enough = Toad(13, gp: 400);
        enough.Stacks = 9;
        Assert.False(Thaliak(Kit.Engine().NextAction(enough.Build())));
        // Short of the GP for Chum: one Thaliak's Favor first.
        var shortGp = Toad(13, gp: 50);
        shortGp.Stacks = 9;
        Assert.True(Thaliak(Kit.Engine().NextAction(shortGp.Build())));
        // No intuition: upkeep as before.
        var none = Toad(13, gp: 400);
        none.Stacks = 9;
        none.Intuition = false;
        Assert.True(Thaliak(Kit.Engine().NextAction(none.Build())));
    }
}
