using System;
using OceanFisher.Core.Pure;
using Xunit;
using Xunit.Abstractions;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// 16:20 of 2026-12-20, the Northern Strait of Merlthor's current at night (Krill): a Double Hook on a Coccosteus
/// (79 x 2) at 490 GP, then two Mopbeards (198, x7 on a Triple Hook) hooked single with 90 GP.
/// </summary>
public class GpForBigFishTests
{
    private readonly ITestOutputHelper output;
    public GpForBigFishTests(ITestOutputHelper output) => this.output = output;

    private static Mission Strong(int progress) => new(3, "Catch fish with a strong bite (!!)", MissionKind.Tug, Tug.Strong, 0, Array.Empty<uint>(), 30, progress);

    private static Snap Strait(float left, int gp, bool prize = false)
    {
        var s = new Snap { Main = 243, Spectral = 244, Time = TimeOfDay.Night, Gp = gp, MaxGp = 1032, CurrentBait = Kit.Krill, ZoneLeft = left + 80, PrizeActive = prize }
            .Spectralize(left);
        s.Missions.Add(Strong(10));
        return s;
    }

    private HookDecision Bite(Snap s, float t)
    {
        var d = Kit.Engine().OnBite(s.Build(), Tug.Strong, t, Kit.Krill);
        output.WriteLine($"{d.Kind}: {d.Why}");
        return d;
    }

    [Fact]
    public void A_lesser_fish_leaves_the_gp_for_a_big_one_still_to_bite()
    {
        // 490 GP, 131 s of the current left: the 400 of a Double Hook on Coccosteus would leave none for Mopbeard.
        Assert.Equal(HookKind.Hook, Bite(Strait(131, 490), 12f).Kind);
        // Mopbeard itself gets the multi hook the GP allows.
        Assert.Equal(HookKind.DoubleHook, Bite(Strait(131, 490), 7f).Kind);
    }

    [Fact]
    public void Prize_catch_doubles_the_multi_hook_it_is_under()
    {
        var d = Bite(Strait(131, 760, prize: true), 7f);
        Assert.Equal(HookKind.TripleHook, d.Kind);
        Assert.Contains("396x7 = 2772 large", d.Why);
    }
}
