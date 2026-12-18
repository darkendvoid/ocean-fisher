using System;
using System.Collections.Generic;

namespace OceanFisher.Core.Pure;

/// <summary>User-tunable knobs of the fishing strategy (section 5 of DESIGN.md).</summary>
public sealed record StrategySettings
{
    public bool UseDoubleHook { get; init; } = true;
    public bool UseTripleHook { get; init; } = true;
    public bool UseIdenticalCast { get; init; } = true;
    public bool UseMakeshiftBait { get; init; } = true;
    /// <summary>
    /// Prize Catch (200 GP: the next fish is large-sized, worth double and moochable): when a plan's fish to mooch
    /// couldn't be otherwise, and for points with GP to spare.
    /// </summary>
    public bool UsePrizeCatch { get; init; } = true;
    /// <summary>Chum (100 GP: the next fish bites 40% sooner) in an intuition chase, and when GP is full.</summary>
    public bool UseChum { get; init; } = true;
    public bool UseThaliaksFavor { get; init; } = true;
    public bool UseCordials { get; init; } = true;
    public bool ChaseBlueFishInPointsMode { get; init; } = true;
    /// <summary>Value mission catches by the chance the rest of the voyage can finish the mission (<see cref="MissionPlanner"/>).</summary>
    public bool UseMissionLookAhead { get; init; } = true;
    /// <summary>
    /// Before a stop's spectral current, fish for the zone's "Spectral" fish, whose catch can start one, and hold off
    /// intuition chases for points until the current has come (missing fish always come first).
    /// </summary>
    public bool FishForSpectralCurrent { get; init; } = true;

    /// <summary>A Triple Hook is only used when the expected points of the bite reach this value.</summary>
    public int TripleHookMinValue { get; init; } = 700;
    public int DoubleHookMinValue { get; init; } = 200;

    /// <summary>Leveling: extra value of every landed fish on top of its points.</summary>
    public int LevelingValuePerFish { get; init; } = 40;

    /// <summary>Cordials in order of preference (the HQ variant, id + 1 000 000, is preferred when in the bag).</summary>
    public IReadOnlyList<uint> CordialIds { get; init; } = new uint[] { 12669, 6141, 16911 };

    /// <summary>Obsolete: missions are now valued by the real end-of-voyage multipliers (<see cref="BonusPlanner"/>); unused.</summary>
    public double MissionBoostPerMission { get; init; } = 0.1;

    /// <summary>
    /// Below this many seconds left in the zone nothing new is started: the game refuses casts (and fishing actions
    /// need a line in the water) for the last 30 seconds of a stop, so the line is left to finish and we wait.
    /// </summary>
    public float MinCastSeconds { get; init; } = 31f;
}

/// <summary>Game ids the strategy uses (section 2 of DESIGN.md).</summary>
internal static class FishingIds
{
    public const uint DoubleHook = 269;
    public const uint TripleHook = 27523;
    public const uint IdenticalCast = 4596;
    public const uint ThaliaksFavor = 26804;
    public const uint Mooch = 297;
    public const uint MoochII = 268;
    public const uint SurfaceSlap = 4595;
    public const uint MakeshiftBait = 26805;

    public const int DoubleHookGp = 400;
    public const int TripleHookGp = 700;
    public const int IdenticalCastGp = 350;
    public const int SurfaceSlapGp = 200;
    public const int MoochIIGp = 100;
    public const int MakeshiftBaitStacks = 5;
    public const uint Chum = 4104;
    public const uint PrizeCatch = 26806;
    public const int ChumGp = 100;
    public const int PrizeCatchGp = 200;
    /// <summary>
    /// Chum shortens the wait once the line is in (the wiki says by 40%). How much it really does is only known within a
    /// range: 1.5 s + 0.6 of the rest fit the 42 bites of the 18:00-22:00 voyages of 2026-12-13, but on 2026-12-14
    /// Spectral Megalodon, Little Leviathan and Spectral Discus bit under it at 11.4, 10.8 and 12.0 s, which 0.6 puts
    /// 1-2 s before their windows (19, 18, 21 s); they need about 0.54. Quick fish (Silkweft Prawn 2.6 s, Jade Mantis
    /// Shrimp 3.3 s) need 0.62 or more. The planning uses the middle; a bite is matched against the whole range.
    /// </summary>
    public const float ChumBiteFactor = 0.56f;
    public const float ChumFactorLow = 0.5f, ChumFactorHigh = 0.62f;
    /// <summary>
    /// The part of a bite time (counted from the cast) that Chum leaves alone: the cast itself (the quick spectral fish
    /// of 2-4 s bit at 2.1-3.3 s under Chum, which a plain factor puts well past their windows).
    /// </summary>
    public const float ChumUnscaledSeconds = 1.5f;

    /// <summary>
    /// From using Chum to the line going out (155 Chum casts in the logs of 2026-12-15 to 18: median 1.0 s). An intuition's
    /// time left is counted from the cast, so a cast that waits for Chum has this much less (02:00 voyage of 2026-12-18:
    /// Chum used for Cieldalaes Geode with 9 s left, which a chummed bite at 7.9 s fits only without this second).
    /// </summary>
    public const float ChumUseSeconds = 1f;

    /// <summary>When a fish that usually bites <paramref name="usual"/> s after the cast bites under Chum.</summary>
    public static double ChumBite(double usual) =>
        usual <= ChumUnscaledSeconds ? usual : ChumUnscaledSeconds + (usual - ChumUnscaledSeconds) * ChumBiteFactor;

    private static float Usual(float underChum, float factor) =>
        underChum <= ChumUnscaledSeconds ? underChum : ChumUnscaledSeconds + (underChum - ChumUnscaledSeconds) / factor;

    /// <summary>The usual bite time of a fish that bit <paramref name="underChum"/> s after a cast under Chum: the middle of the range.</summary>
    public static float UsualBite(float underChum) =>
        (Usual(underChum, ChumFactorLow) + Usual(underChum, ChumFactorHigh)) / 2;

    /// <summary>How far the usual bite time may lie either side of <see cref="UsualBite"/>.</summary>
    public static float ChumSpread(float underChum) =>
        (Usual(underChum, ChumFactorLow) - Usual(underChum, ChumFactorHigh)) / 2;

    /// <summary>
    /// GP regenerated per second while fishing: +96 in 37 s and +104 in 43 s with nothing spent (20:00 voyage of
    /// 2026-12-13, max GP 1032).
    /// </summary>
    public const double GpRegenPerSecond = 2.4;
    public const int ThaliaksFavorGp = 150;
    public const int TripleHookLevel = 90;

    public const uint HqOffset = 1_000_000;

    public const uint Ragworm = 29714, Krill = 29715, PlumpWorm = 29716, VersatileLure = 29717;

    public static bool IsOceanBait(uint id) => id is >= Ragworm and <= VersatileLure;

    /// <summary>Strip the HQ offset of an item id.</summary>
    public static uint Norm(uint id) => id >= HqOffset ? id - HqOffset : id;

    public static string BaitName(uint id) => id switch
    {
        29714 => "Ragworm",
        29715 => "Krill",
        29716 => "Plump Worm",
        29717 => "Versatile Lure",
        2587 => "Pill Bug",
        2591 => "Rat Tail",
        2603 => "Glowworm",
        2606 => "Northern Krill",
        2613 => "Shrimp Cage Feeder",
        2619 => "Heavy Steel Jig",
        12704 => "Stonefly Nymph",
        27590 => "Squid Strip",
        36593 => "Mackerel Strip",
        _ => "bait " + id,
    };
}
