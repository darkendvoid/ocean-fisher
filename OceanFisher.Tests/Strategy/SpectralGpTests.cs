using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// One River voyage of 2026-12-13: both spectral currents were fished with single hooks at full GP (bites under the
/// 200-point Double Hook minimum, GP kept for a Triple Hook that Thaliak's Favor could have refilled), and one ended
/// with 864 GP and 10 Angler's Art unspent. Also the Chum bite model fitted to that voyage's bites.
/// </summary>
public class SpectralGpTests
{
    // Heavenskey / Navigator's Print: weak, 2-4 s on Plump Worm, about 70 points, Double Hook 2: under 200 expected.
    private const float WeakQuick = 2.5f;

    [Fact]
    public void A_cheap_bite_is_single_hooked_while_the_current_has_worthy_hooks_to_come()
    {
        var snap = new Snap { Time = TimeOfDay.Sunset, Gp = 1000, MaxGp = 1000, CurrentBait = Kit.Plump }.Spectralize(110);
        Assert.Equal(HookKind.Hook, Kit.Engine().OnBite(snap.Build(), Tug.Weak, WeakQuick, Kit.Plump).Kind);
    }

    [Fact]
    public void GP_the_rest_of_the_current_cannot_spend_goes_on_a_cheap_bite()
    {
        var engine = Kit.Engine();
        // 8 s left: one more cast at most, so most of the GP would be lost when the current ends.
        var snap = new Snap { Time = TimeOfDay.Sunset, Gp = 1000, MaxGp = 1000, CurrentBait = Kit.Plump }.Spectralize(8);
        var d = engine.OnBite(snap.Build(), Tug.Weak, WeakQuick, Kit.Plump);
        Assert.Equal(HookKind.TripleHook, d.Kind);
        Assert.Contains("would go unused", d.Why);
        // Too little GP for a Triple Hook: a Double Hook.
        snap.Gp = 600;
        d = engine.OnBite(snap.Build(), Tug.Weak, WeakQuick, Kit.Plump);
        Assert.Equal(HookKind.DoubleHook, d.Kind);
        Assert.Contains("would go unused", d.Why);
        // Not in a spectral current: the minimum stands.
        snap = new Snap { Time = TimeOfDay.Sunset, Gp = 1000, MaxGp = 1000, CurrentBait = Kit.Plump };
        Assert.Equal(HookKind.Hook, engine.OnBite(snap.Build(), Tug.Weak, WeakQuick, Kit.Plump).Kind);
    }

    [Fact]
    public void Thaliaks_favor_refills_the_gp_a_double_hook_takes_from_the_next_triple_hook()
    {
        var engine = Kit.Engine();
        // Ghost Shark (strong, 3-4 s): a Double Hook, but 1000 - 400 leaves too little for a Funnel Shark Triple Hook ...
        var snap = new Snap { Time = TimeOfDay.Sunset, Gp = 1000, MaxGp = 1000, CurrentBait = Kit.Plump }.Spectralize(110);
        Assert.Equal(HookKind.Hook, engine.OnBite(snap.Build(), Tug.Strong, 3.5f, Kit.Plump).Kind);
        // ... unless Thaliak's Favor puts 150 back.
        snap.Stacks = 3;
        Assert.Equal(HookKind.DoubleHook, engine.OnBite(snap.Build(), Tug.Strong, 3.5f, Kit.Plump).Kind);
    }

    [Theory]
    // Bites under Chum on the 20:00 voyage of 2026-12-13, and the windows they came from (usual, from the cast).
    [InlineData(2.7f, 3, 4)]    // Jade Mantis Shrimp (Krill)
    [InlineData(2.6f, 3, 4)]    // Mermaid Scale
    [InlineData(2.1f, 2, 3)]    // Snapping Koban (Plump Worm)
    [InlineData(2.6f, 2, 3)]    // Silkweft Prawn
    [InlineData(13.7f, 17, 27)] // Marine Matanga (Ragworm)
    [InlineData(8.4f, 11, 16)]  // Yanxian Sturgeon (Plump Worm)
    [InlineData(4.0f, 5, 7)]    // Sirensong Mussel
    public void A_bite_under_chum_maps_back_into_its_usual_window(float underChum, float min, float max)
    {
        var usual = FishingIds.UsualBite(underChum);
        Assert.InRange(usual, min - 0.5f, max + 0.5f);
        Assert.Equal(underChum, (float)FishingIds.ChumBite(usual), 3);
    }
}
