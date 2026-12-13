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
    /// <summary>Prize Catch (200 GP: the next fish is large-sized, so Mooch takes it) when a plan's fish to mooch couldn't be otherwise.</summary>
    public bool UsePrizeCatch { get; init; } = true;
    /// <summary>Chum (100 GP: the next fish bites 40% sooner) in an intuition chase, and when GP is full.</summary>
    public bool UseChum { get; init; } = true;
    public bool UseThaliaksFavor { get; init; } = true;
    public bool UseCordials { get; init; } = true;
    public bool ChaseBlueFishInPointsMode { get; init; } = true;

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
    /// <summary>Chum shortens the time before the next fish bites by 40% (wiki): its bite windows are 0.6 of the usual.</summary>
    public const float ChumBiteFactor = 0.6f;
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
