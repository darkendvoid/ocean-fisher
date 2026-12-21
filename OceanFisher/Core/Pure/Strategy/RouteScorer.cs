using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>Scores a voyage for the voyage picker (DESIGN.md section 5, "Route scoring").</summary>
public static class RouteScorer
{
    public const double SpectralSeconds = 120;
    public const double NormalSeconds = 300;
    public const double BlueFishBonus = 500;

    /// <summary>Baits that can be bought in Limsa (ocean baits and Syneyhil's); other baits count as missing by default.</summary>
    public static bool DefaultHasBait(uint id) => FishingIds.IsOceanBait(id) || id is 2587 or 2591 or 2603 or 2606 or 2613;

    /// <summary>False when the route's prerequisite quest is not done (<paramref name="canFishRoute"/> gets the quest id).</summary>
    public static bool Eligible(Voyage voyage, Func<uint, bool>? canFishRoute) =>
        voyage.Route.PrerequisiteQuest == 0 || canFishRoute == null || canFishRoute(voyage.Route.PrerequisiteQuest);

    /// <summary>
    /// MissingFish: number of uncaught fish catchable on the route (time-of-day matched, blue fish included).
    /// Points / Leveling: sum over stops of best spectral EV/s x 120 s + best normal EV/s x 300 s, plus 500 per
    /// reachable blue fish. Ineligible routes score 0.
    /// </summary>
    /// <param name="isCaught">Item id already in the fish log (true for fish that are not log-able).</param>
    /// <param name="canFishRoute">Receives <c>PrerequisiteQuest</c>; true when that quest is complete. Null = allowed.</param>
    /// <param name="hasBait">Bait item id is (or will be) in the bag. Null = <see cref="DefaultHasBait"/>.</param>
    public static double Score(Goal goal, Voyage voyage, IFishData data, Func<uint, bool> isCaught,
        Func<uint, bool>? canFishRoute = null, Func<uint, bool>? hasBait = null, StrategySettings? settings = null)
    {
        if (!Eligible(voyage, canFishRoute)) return 0;
        var st = settings ?? new StrategySettings();
        var has = hasBait ?? DefaultHasBait;
        var av = new Availability(data);

        if (goal == Goal.MissingFish) return MissingOn(voyage.Route.Stops, data, isCaught, has);

        var ev = new BaitEvaluator(data, av, st);
        double score = 0;
        var blue = new HashSet<uint>();
        var stats = new RouteBonusStats();
        foreach (var stop in voyage.Route.Stops)
        {
            score += BestEv(data, av, ev, goal, stop, true, has, isCaught, st, stats);
            score += BestEv(data, av, ev, goal, stop, false, has, isCaught, st, stats);
            if (st.ChaseBlueFishInPointsMode)
                foreach (var f in av.AtSpot(stop.SpectralSpotId))
                    if (f.Legendary && Availability.TimeOk(f, stop.Time) && Reachable(data, f, has, new HashSet<uint>(), 0))
                        blue.Add(f.ItemId);
        }
        stats.BlueReachable = blue.Count > 0;
        // Expected end-of-voyage multiplier (mantas, shrimp, spectral catches, 4-star, 5-star).
        var multiplier = BonusPlanner.RouteMultiplier(stats, st.ChaseBlueFishInPointsMode);
        return (score + blue.Count * BlueFishBonus) * multiplier;
    }

    /// <summary>
    /// Number of fish missing from the log that can be caught at these stops (time of day matched, blue fish included,
    /// and reachable with the baits <paramref name="hasBait"/> allows, mooches and intuition requirements followed).
    /// </summary>
    public static int MissingOn(IEnumerable<StopInfo> stops, IFishData data, Func<uint, bool> isCaught, Func<uint, bool>? hasBait = null)
    {
        var has = hasBait ?? DefaultHasBait;
        var av = new Availability(data);
        var missing = new HashSet<uint>();
        foreach (var stop in stops)
            foreach (var spot in new[] { stop.MainSpotId, stop.SpectralSpotId })
                foreach (var f in av.AtSpot(spot))
                    if (Availability.TimeOk(f, stop.Time) && !isCaught(f.ItemId) && Reachable(data, f, has, new HashSet<uint>(), 0))
                        missing.Add(f.ItemId);
        return missing.Count;
    }

    /// <summary>
    /// The fish missing from the log at these stops that only the time of day keeps from <see cref="MissingOn"/>: the
    /// bait could catch them, but they bite at other times ("Hells' Claw is missing but bites only at sunset"). 18:16 of
    /// 2026-12-20: Open Ruby Sea at night had only Hells' Claw (sunset only) missing, and the log said nothing of it.
    /// </summary>
    public static IReadOnlyList<string> MissingOutsideTime(IEnumerable<StopInfo> stops, IFishData data, Func<uint, bool> isCaught, Func<uint, bool>? hasBait = null)
    {
        var has = hasBait ?? DefaultHasBait;
        var av = new Availability(data);
        var names = new List<string>();
        foreach (var stop in stops)
            foreach (var spot in new[] { stop.MainSpotId, stop.SpectralSpotId })
                foreach (var f in av.AtSpot(spot))
                    if (!Availability.TimeOk(f, stop.Time) && !isCaught(f.ItemId) && Reachable(data, f, has, new HashSet<uint>(), 0))
                    {
                        var text = $"{f.Name} is missing but bites {OnlyAt(f)}";
                        if (!names.Contains(text)) names.Add(text);
                    }
        return names;
    }

    /// <summary>"only at sunset", "only at sunset or night".</summary>
    internal static string OnlyAt(FishInfo f) => "only at " + string.Join(" or ", f.Times!.Select(x => x.ToString().ToLowerInvariant()));

    /// <summary>
    /// Number of fish missing from the log at these stops' spots at any time of day, whatever the baits: what the
    /// route has left, of which <see cref="MissingOn"/> is what this voyage can catch.
    /// </summary>
    public static int UncaughtOn(IEnumerable<StopInfo> stops, IFishData data, Func<uint, bool> isCaught)
    {
        var av = new Availability(data);
        var missing = new HashSet<uint>();
        foreach (var stop in stops)
            foreach (var spot in new[] { stop.MainSpotId, stop.SpectralSpotId })
                foreach (var f in av.AtSpot(spot))
                    if (!isCaught(f.ItemId)) missing.Add(f.ItemId);
        return missing.Count;
    }

    /// <summary>Points of the best bait in the bag for this stop and current type over its duration; feeds <paramref name="stats"/>.</summary>
    private static double BestEv(IFishData data, Availability av, BaitEvaluator ev, Goal goal, StopInfo stop,
        bool spectral, Func<uint, bool> has, Func<uint, bool> isCaught, StrategySettings st, RouteBonusStats stats)
    {
        var spot = spectral ? stop.SpectralSpotId : stop.MainSpotId;
        var seconds = spectral ? SpectralSeconds : NormalSeconds;
        var ctx = new EvalContext(spot, stop.Time, null, spectral, false, goal, spectral && st.UseTripleHook, false,
            Array.Empty<Mission>(), isCaught, null, (float)seconds, false);
        BaitEval? best = null;
        foreach (var bait in av.AtSpot(spot).SelectMany(f => f.Baits).Select(b => b.BaitId).Distinct().Where(has))
        {
            var e = ev.Evaluate(ctx, bait);
            if (best == null || e.EvPerSec > best.EvPerSec) best = e;
        }
        if (best == null || best.AvgCycle <= 0) return 0;
        // Expected catches per second by bonus category (each attempt takes AvgCycle seconds on average).
        foreach (var fp in best.Dist.Fish)
        {
            var perSec = fp.P * ev.Yield(ctx, fp.Fish) / best.AvgCycle;
            var n = perSec * seconds;
            foreach (var cat in data.BonusCategories(fp.Fish.ItemId))
                stats.CategoryCatches[cat] = stats.CategoryCatches.GetValueOrDefault(cat) + n;
            if (spectral) stats.SpectralCatches += n;
            if (fp.Fish.Stars == 4) stats.FourStarCatches += n;
        }
        return best.EvPerSec * seconds;
    }

    private static bool Reachable(IFishData data, FishInfo f, Func<uint, bool> has, HashSet<uint> seen, int depth)
    {
        if (!seen.Add(f.ItemId) || depth > 6) return false;
        foreach (var r in f.Intuition)
            if (data.Fish(r.ItemId) is not { } rf || !Reachable(data, rf, has, new HashSet<uint>(seen), depth + 1)) return false;
        if (f.Baits.Any(b => has(b.BaitId))) return true;
        return f.Mooches.Any(m => data.Fish(m.BaitId) is { } mf && Reachable(data, mf, has, new HashSet<uint>(seen), depth + 1));
    }
}
