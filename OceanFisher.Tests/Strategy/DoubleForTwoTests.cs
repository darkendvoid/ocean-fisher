using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// Voyages of 2026-12-22: a requirement fish of a missing fish's intuition, two still needed, was hooked single with
/// about 1000 GP (Coral Manta at 00:11:31, Akupara at 16:03:08), and both chases ended at 1/2. One Double Hook lands both
/// (22:14:39: two Great Grandmarlin, and the intuition started at once).
/// </summary>
public class DoubleForTwoTests
{
    private const uint HiAetherlouse = 29761, CaptainsPen = 51223, ShrimpCageFeeder = 2613, RatTail = 2591;

    private static Snap Coral(int gp, int have = 0, bool logged = false)
    {
        var s = new Snap
        {
            Main = 239, Spectral = 240, Time = TimeOfDay.Night, Gp = gp, MaxGp = 1032, CurrentBait = HiAetherlouse,
            Last = HiAetherlouse, LastLarge = true, CanMooch = true,
        }.Spectralize(112).With(ShrimpCageFeeder, 20);
        if (have > 0) s.Caught[Kit.Id("Great Grandmarlin")] = have;
        return logged ? s.MissingOnly() : s.MissingOnly("Coral Manta");
    }

    private static HookDecision Marlin(Snap s) => Kit.Engine().OnBite(s.Build(), Tug.Strong, 2.9f, HiAetherlouse);

    private static Snap Sothis(int gp, bool logged = false)
    {
        var s = new Snap { Time = TimeOfDay.Night, Gp = gp, MaxGp = 1032, CurrentBait = Kit.Ragworm }.Spectralize(170);
        return logged ? s.MissingOnly() : s.MissingOnly("Sothis");
    }

    private static HookDecision Heavenskey(Snap s) => Kit.Engine().OnBite(s.Build(), Tug.Weak, 2.6f, Kit.Ragworm);

    [Fact]
    public void Coral_manta_00_11_31_two_great_grandmarlin_at_once()
    {
        var d = Marlin(Coral(950));
        Assert.Equal(HookKind.DoubleHook, d.Kind);
        Assert.Contains("2 more (0/2)", d.Why);
        // Mooched, so no Identical Cast to fall back on: the Double Hook's own GP is enough.
        Assert.Equal(HookKind.DoubleHook, Marlin(Coral(400)).Kind);
        Assert.Equal(HookKind.Hook, Marlin(Coral(399)).Kind);
    }

    [Fact]
    public void Akupara_16_03_08_two_cieldalaes_roosterfish_at_once()
    {
        var s = new Snap
        {
            Main = 334, Spectral = 335, Time = TimeOfDay.Sunset, Gp = 1000, MaxGp = 1032, CurrentBait = CaptainsPen,
            Last = CaptainsPen, LastLarge = true, CanMooch = true,
        }.Spectralize(31).MissingOnly("Akupara");
        var d = Kit.Engine().OnBite(s.Build(), Tug.Strong, 3.9f, CaptainsPen);
        Assert.Equal(HookKind.DoubleHook, d.Kind);
        Assert.Contains("2 more (0/2)", d.Why);
    }

    [Fact]
    public void A_heavenskey_at_0_of_2_is_doubled_for_sothis()
    {
        var d = Heavenskey(Sothis(950));
        Assert.Equal(HookKind.DoubleHook, d.Kind);
        Assert.Equal(Kit.Id("Heavenskey"), d.LikelyFish);
        Assert.Contains("2 more (0/2)", d.Why);
        Assert.Equal(HookKind.Hook, Heavenskey(Sothis(399)).Kind);
    }

    [Fact]
    public void Off_the_bait_the_double_hook_must_leave_a_chum_for_the_try()
    {
        Assert.Equal(HookKind.Hook, Heavenskey(Sothis(450)).Kind);
        Assert.Equal(HookKind.DoubleHook, Heavenskey(Sothis(500)).Kind);
        var favor = Sothis(450);
        favor.Stacks = 3;   // 150 GP back with Thaliak's Favor
        Assert.Equal(HookKind.DoubleHook, Heavenskey(favor).Kind);
    }

    [Fact]
    public void No_double_hook_when_it_does_not_cover_what_is_needed()
    {
        // Drunkfish needs 3 Galadion Chovy and a Double Hook lands 2.
        static HookDecision Chovy(int have)
        {
            var s = new Snap { Gp = 1000, MaxGp = 1032, CurrentBait = Kit.Krill, ZoneLeft = 400, SpectralDone = true }
                .MissingOnly("Drunkfish");
            if (have > 0) s.Caught[Kit.Id("Galadion Chovy")] = have;
            return Kit.Engine().OnBite(s.Build(), Tug.Weak, 11, Kit.Krill);
        }
        var none = Chovy(0);
        Assert.Equal(HookKind.Hook, none.Kind);
        Assert.Contains("next step of the plan", none.Why);
        var two = Chovy(1);
        Assert.Equal(HookKind.DoubleHook, two.Kind);
        Assert.Contains("2 more (1/3)", two.Why);
    }

    [Fact]
    public void A_logged_targets_chase_is_hooked_as_before()
    {
        // With nothing missing, the chase is the points one.
        var sothis = Heavenskey(Sothis(950, logged: true));
        Assert.Equal(HookKind.Hook, sothis.Kind);
        Assert.Contains("next step of the plan", sothis.Why);
        var marlin = Marlin(Coral(950, logged: true));
        Assert.Equal(HookKind.Hook, marlin.Kind);
        Assert.Contains("next step of the plan", marlin.Why);
    }

    // ----------------------------------------------------------------------------------- the last one needed

    private static HookDecision LastEel(int gp, int stacks = 0, bool logged = false)
    {
        var s = new Snap
        {
            Main = 241, Spectral = 242, Time = TimeOfDay.Sunset, Gp = gp, MaxGp = 1032, CurrentBait = Kit.Plump,
            Stacks = stacks, Caught = new() { [Kit.Id("Silencer")] = 1 },
        }.Spectralize(110).With(RatTail, 20);
        if (logged) s.MissingOnly();
        else s.MissingOnly("Stonescale");
        return Kit.Engine().OnBite(s.Build(), Tug.Strong, 8, Kit.Plump);
    }

    [Fact]
    public void The_last_eel_is_multi_hooked_only_as_far_as_the_trys_gp_allows()
    {
        // 700 for the Triple Hook and 400 for Surface Slap and two Chums, Thaliak's Favor counted.
        Assert.Equal(HookKind.TripleHook, LastEel(972, stacks: 6).Kind);
        Assert.Equal(HookKind.DoubleHook, LastEel(972).Kind);
        Assert.Equal(HookKind.Hook, LastEel(750).Kind);
        // Logged: as before, a multi hook from 900 GP (200 left after a Triple Hook).
        Assert.Equal(HookKind.DoubleHook, LastEel(972, stacks: 6, logged: true).Kind);
        var logged = LastEel(899, stacks: 6, logged: true);
        Assert.Equal(HookKind.Hook, logged.Kind);
        Assert.Contains("next step of the plan", logged.Why);
        Assert.Equal(HookKind.TripleHook, LastEel(899, stacks: 6).Kind);
    }
}
