using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// Voyages of 2026-12-21 to 23: in most spectral intuitions the wrong first bite was let go 3.5-5 s in, and the engine then
/// cast for points. The let-go counted on the Chum of the cast that had just bitten, and the recast asked 300 GP for a
/// Chum (200 of it for a Surface Slap that had already been used).
/// </summary>
public class RecastAfterLetGoTests
{
    private const uint Chum = 4104, SurfaceSlap = 4595;

    /// <summary>Sothis's intuition with a Glowworm on: two Heavenskey and a Navigator's Print earned it.</summary>
    private static Snap Sothis(float left, int gp, bool chumUp = false, bool slapped = true, TimeOfDay time = TimeOfDay.Night) => new Snap
    {
        Time = time, Gp = gp, MaxGp = 1032, CurrentBait = Kit.Glowworm, Intuition = true, IntuitionLeft = left,
        EarnedBy = new() { [Kit.Id("Heavenskey")] = 2, [Kit.Id("Navigator's Print")] = 1 },
        Last = Kit.Id("Heavenskey"), CanSlap = true, Slapped = slapped, ChumActive = chumUp,
    }.Spectralize(90).MissingOnly("Sothis");

    private static HookKind Bite(Snap s) => Kit.Engine().OnBite(s.Build(), Tug.Weak, 3, Kit.Glowworm).Kind;

    private static FishingAction Next(Snap s) => Kit.Engine().NextAction(s.Build());

    private static bool Uses(FishingAction a, uint action) => a is UseFishingAction u && u.ActionId == action;

    [Theory]
    [InlineData(218)]   // 08:05:12 of 2026-12-22
    [InlineData(140)]   // 20:11:28 of 2026-12-22
    public void Sothis_is_cast_for_again_with_a_chum_after_the_let_go(int gp)
    {
        Assert.Equal(HookKind.LetGo, Bite(Sothis(11, gp, chumUp: true)));
        Assert.True(Uses(Next(Sothis(9, gp)), Chum));
        // Chum up: the cast, with the Glowworm already on.
        Assert.IsType<Cast>(Next(Sothis(8, gp - 100, chumUp: true)));
    }

    [Fact]
    public void No_let_go_without_the_gp_for_the_next_casts_chum()
    {
        // 22:11:50 of 2026-12-21: 36 GP. The Chum that was up went with the cast that bit.
        Assert.NotEqual(HookKind.LetGo, Bite(Sothis(11, 36, chumUp: true)));
    }

    [Fact]
    public void No_let_go_and_no_recast_with_too_little_time()
    {
        // 9 s at the bite: 7 after the let-go, 6 after Chum, and Sothis takes 6.7 even under it.
        Assert.NotEqual(HookKind.LetGo, Bite(Sothis(9, 500, chumUp: true)));
        var next = Next(Sothis(6, 500));
        Assert.False(Uses(next, Chum));
        Assert.False(next is ChangeBait { BaitId: Kit.Glowworm });
    }

    [Fact]
    public void The_slaps_200_gp_is_still_held_while_a_slap_is_planned()
    {
        // The Heavenskey not slapped yet: at 250 GP it is slapped first, which leaves no Chum, so no let-go.
        Assert.True(Uses(Next(Sothis(11, 250, slapped: false)), SurfaceSlap));
        Assert.NotEqual(HookKind.LetGo, Bite(Sothis(11, 250, chumUp: true, slapped: false)));
        Assert.Equal(HookKind.LetGo, Bite(Sothis(11, 300, chumUp: true, slapped: false)));
        // Drunkfish's 60 s: 150 GP is kept until it has grown to a Surface Slap's.
        var drunkfish = new Snap
        {
            Gp = 150, MaxGp = 1032, CurrentBait = Kit.Krill, Intuition = true, IntuitionLeft = 59,
            EarnedBy = new() { [Kit.Id("Galadion Chovy")] = 3 }, Last = Kit.Id("Galadion Chovy"), CanSlap = true,
        }.MissingOnly("Drunkfish");
        Assert.False(Uses(Next(drunkfish), Chum));
        drunkfish.Slapped = true;
        Assert.True(Uses(Next(drunkfish), Chum));
    }

    [Fact]
    public void A_slap_whose_gp_cannot_come_in_time_does_not_hold_the_chum_back()
    {
        // 11 s of intuition: 150 GP grows to 176, never a Surface Slap's 200.
        Assert.True(Uses(Next(Sothis(11, 150, slapped: false)), Chum));
    }

    [Fact]
    public void A_legendary_outside_its_time_is_still_not_chased()
    {
        var day = Sothis(11, 500, chumUp: true, time: TimeOfDay.Day);
        Assert.NotEqual(HookKind.LetGo, Bite(day));
        day.ChumActive = false;
        var next = Next(day);
        Assert.False(Uses(next, Chum));
        Assert.DoesNotContain("Sothis", next.Why);
    }
}
