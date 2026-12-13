using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>One cast of a plan: with a bait, or a mooch of the previous catch.</summary>
internal sealed record PathStep(bool IsMooch, uint BaitOrFishId, FishInfo Catch, double P, double Cycle)
{
    /// <summary>Expected time to land the fish at this step: one cycle divided by the chance of the bite.</summary>
    public double Seconds => P > 0 ? Cycle / P : double.PositiveInfinity;
}

/// <summary>Casts needed to land a fish, in order, with the expected time (each step costs cycle / p).</summary>
internal sealed record CatchPath(IReadOnlyList<PathStep> Steps, double Seconds)
{
    /// <summary>Sum of the cycle times of the steps (one cast each), ignoring the odds: the "clearly enough time" check.</summary>
    public double CycleSeconds => Steps.Sum(x => x.Cycle);
    public PathStep First => Steps[0];
    public PathStep Last => Steps[^1];
}

/// <summary>
/// Finds how to land a given fish with what is in the bag: directly with a bait, or by mooching, to any depth
/// (e.g. Captain's Pen -> mooch Cieldalaes Roosterfish -> mooch Akupara). Picks the path with the least expected time.
/// A fish just caught that can be mooched makes that mooch step free.
/// </summary>
internal sealed class PathFinder
{
    private const int MaxDepth = 6;
    private const double FreeMoochDiscount = 0.6;

    private readonly IFishData data;
    private readonly BaitEvaluator ev;
    private readonly StrategySettings st;

    public PathFinder(IFishData data, BaitEvaluator ev, StrategySettings? settings = null)
    {
        this.data = data;
        this.ev = ev;
        st = settings ?? new StrategySettings();
    }

    private static bool Have(FishingSnapshot s, uint id) => s.Inventory.TryGetValue(id, out var n) && n > 0;

    private static bool CanMoochNow(FishingSnapshot s, uint fishId) =>
        MoochPlanner.CanMoochLast(s) && s.LastCatch is { } l && FishingIds.Norm(l) == fishId;

    /// <param name="c">Context in which <paramref name="target"/> is available (intuition on for intuition fish).</param>
    /// <param name="excludeBaits">Baits not to use (kept for the final cast).</param>
    public CatchPath? Find(FishingSnapshot s, EvalContext c, FishInfo target, ISet<uint>? excludeBaits = null) =>
        Find(s, c, target, excludeBaits, new HashSet<uint> { target.ItemId }, 0);

    private CatchPath? Find(FishingSnapshot s, EvalContext c, FishInfo target, ISet<uint>? exclude,
        HashSet<uint> visited, int depth)
    {
        CatchPath? best = null;
        var bestKey = double.MaxValue;   // Seconds, discounted for paths that mooch the fish in hand

        foreach (var o in target.Baits)
        {
            if (!Have(s, o.BaitId) || (exclude?.Contains(o.BaitId) ?? false)) continue;
            var p = ev.P(c, o.BaitId, target);
            if (p <= 0) continue;
            var cyc = ev.CycleSeconds(target, o.BaitId, 1);
            var secs = cyc / p;
            if (secs < bestKey)
            {
                best = new CatchPath(new[] { new PathStep(false, o.BaitId, target, p, cyc) }, secs);
                bestKey = secs;
            }
        }

        if (depth >= MaxDepth) return best;
        foreach (var o in target.Mooches)
        {
            if (visited.Contains(o.BaitId)) continue;
            var source = data.Fish(o.BaitId);
            if (source == null) continue;
            var p = ev.P(c, o.BaitId, target);
            if (p <= 0) continue;
            var cyc = ev.CycleSeconds(target, o.BaitId, 1);
            var secs = cyc / p;

            IReadOnlyList<PathStep> prefix;
            double prefixSecs;
            var free = CanMoochNow(s, source.ItemId);
            if (free) { prefix = Array.Empty<PathStep>(); prefixSecs = 0; }
            else
            {
                if (source.NeedsIntuition && !c.IntuitionFor(source)) continue;
                visited.Add(source.ItemId);
                var sub = Find(s, c, source, exclude, visited, depth + 1);
                visited.Remove(source.ItemId);
                if (sub == null) continue;
                prefix = sub.Steps;
                // An average-sized catch can't be mooched without Mooch II or Makeshift Bait: then the fish to mooch
                // has to be caught again, about every other time.
                prefixSecs = sub.Seconds / MoochPlanner.MoochableChance(s, st);
            }

            var total = prefixSecs + secs;
            // The fish in hand would be wasted otherwise: moochs of it win unless clearly slower.
            var key = free ? total * FreeMoochDiscount : total;
            if (key >= bestKey) continue;
            bestKey = key;
            var steps = new List<PathStep>(prefix) { new(true, o.BaitId, target, p, cyc) };
            best = new CatchPath(steps, total);
        }
        return best;
    }
}
