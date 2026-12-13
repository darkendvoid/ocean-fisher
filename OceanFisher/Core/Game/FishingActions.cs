using System.Collections.Generic;

namespace OceanFisher.Core.Game;

/// <summary>Action, item and status ids of fishing (DESIGN section 2).</summary>
public static class FishingIds
{
    public const uint Cast = 289, Hook = 296, DoubleHook = 269, TripleHook = 27523, Mooch = 297, MoochII = 268,
        IdenticalCast = 4596, ThaliaksFavor = 26804, Rest = 37047, Quit = 299, PrecisionHookset = 4179,
        PowerfulHookset = 4103, PatienceII = 4106, Chum = 4104, PrizeCatch = 26806, SurfaceSlap = 4595,
        MakeshiftBait = 26805;

    public const uint StatusFishersIntuition = 568, StatusIdenticalCast = 1804, StatusSurfaceSlap = 1803,
        StatusAnglersArt = 2778, StatusMakeshiftBait = 2779, StatusPrizeCatch = 2780, StatusChum = 763;

    public const uint HiCordial = 12669, Cordial = 6141, WateredCordial = 16911;

    /// <summary>HQ items are the item id plus this.</summary>
    public const uint HqOffset = 1_000_000;

    /// <summary>The name of a fishing ability for the log ("Action 1234" for one without a name here).</summary>
    public static string AbilityName(uint id) => id switch
    {
        ThaliaksFavor => "Thaliak's Favor",
        SurfaceSlap => "Surface Slap",
        IdenticalCast => "Identical Cast",
        MakeshiftBait => "Makeshift Bait",
        Chum => "Chum",
        PrizeCatch => "Prize Catch",
        _ => $"Action {id}",
    };

    public static readonly uint[] Actions =
    [
        Cast, Hook, DoubleHook, TripleHook, Mooch, MoochII, IdenticalCast, ThaliaksFavor, Rest, Quit, PrecisionHookset,
        PowerfulHookset, PatienceII, Chum, PrizeCatch, SurfaceSlap, MakeshiftBait,
    ];

    /// <summary>Ocean baits (Ragworm, Krill, Plump Worm, Versatile Lure) and the special baits some fish need.</summary>
    public static readonly uint[] KnownBaits =
    [
        29714, 29715, 29716, 29717, 2587, 2591, 2603, 2606, 2613, 2619, 12704, 27590, 36593,
    ];

    public static readonly uint[] DefaultCordials = [HiCordial, Cordial, WateredCordial];
}

/// <summary>What the reader should count besides the baits the current spot's fish list.</summary>
public sealed record FishingReaderOptions(IReadOnlyList<uint> CordialIds, IReadOnlyList<uint> ExtraItemIds)
{
    public static FishingReaderOptions Default { get; } = new(FishingIds.DefaultCordials, FishingIds.KnownBaits);
}
