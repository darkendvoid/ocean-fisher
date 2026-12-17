using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>One bag slot holding fish that may be sold: what it holds and how many.</summary>
public readonly record struct BagStack(int Container, int Slot, uint ItemId, int Quantity);

/// <summary>
/// Keeps room in the bags during a voyage. The game won't cast with no free bag slot (the 18:00 voyage of 2026-12-16
/// lost the last two minutes of a stop, current included, that way), and each new kind of fish takes a slot. When the
/// next stop can bring more new kinds than there are free slots, stacks the desynthesis would take after the voyage
/// are sold to the ship's merchant instead: first those the stops ahead can't refill, the smallest first.
/// </summary>
public static class BagPlanner
{
    /// <summary>Most new kinds of fish one stop is counted as bringing (a stop lands about 8 to 12 new kinds).</summary>
    public const int NewKindsPerStop = 14;

    /// <summary>The slot that must stay free for casting.</summary>
    public const int CastSlot = 1;

    /// <summary>Fish the stops can bring: both fishing holes (the stop and its spectral current) of each.</summary>
    public static IReadOnlySet<uint> FishOf(FishDatabase db, IEnumerable<StopInfo> stops)
    {
        var ids = new HashSet<uint>();
        foreach (var stop in stops)
        {
            foreach (var f in db.FishAt(stop.MainSpotId)) ids.Add(f.ItemId);
            foreach (var f in db.FishAt(stop.SpectralSpotId)) ids.Add(f.ItemId);
        }
        return ids;
    }

    /// <summary>Free slots wanted for the stops: their new kinds (not in the bags yet, at most a stop's worth each) and the casting slot.</summary>
    public static int SlotsWanted(FishDatabase db, IReadOnlyList<StopInfo> stops, IReadOnlySet<uint> inBags)
    {
        var kinds = 0;
        foreach (var stop in stops)
            kinds += Math.Min(NewKindsPerStop, FishOf(db, new[] { stop }).Count(id => !inBags.Contains(id)));
        return kinds + CastSlot;
    }

    /// <summary>
    /// The stacks to sell to have <paramref name="wanted"/> free slots: none when there are enough already. Stacks the
    /// coming stops can't refill go first (selling one the next catch brings back gains nothing), then the smallest
    /// (the least desynthesis given up). The last catch is kept: it may be mooched.
    /// </summary>
    public static IReadOnlyList<BagStack> ToSell(int free, int wanted, IEnumerable<BagStack> sellable, IReadOnlySet<uint> coming, uint? lastCatch)
    {
        var short_ = wanted - free;
        if (short_ <= 0) return Array.Empty<BagStack>();
        return sellable
            .Where(s => s.ItemId != lastCatch && s.Quantity > 0)
            .OrderBy(s => coming.Contains(s.ItemId))
            .ThenBy(s => s.Quantity)
            .ThenBy(s => s.ItemId)
            .Take(short_)
            .ToList();
    }

    /// <summary>The stacks to sell ashore so the desynthesis can start and keep going: the smallest, up to <see cref="AshoreFree"/> free slots.</summary>
    public static IReadOnlyList<BagStack> AshorePlan(int free, IEnumerable<BagStack> sellable)
        => ToSell(free, AshoreFree, sellable, new HashSet<uint>(), null);

    /// <summary>Free slots wanted ashore: a desynthesis can give several items, and a stack desynthesized frees its slot as it goes.</summary>
    public const int AshoreFree = 5;

    /// <summary>Fewer free slots than this ashore and fish are sold first (the desynthesis needs a free slot for each result).</summary>
    public const int AshoreLow = 3;
}
