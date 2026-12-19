using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>Probability that a cast with a bait (or mooch) lands one fish.</summary>
internal sealed record FishProb(FishInfo Fish, double P);

/// <summary>p(f | bait) restricted to available fish. <see cref="Escape"/> is the probability of a wasted cycle.</summary>
internal sealed record Distribution(IReadOnlyList<FishProb> Fish, double Escape)
{
    public static readonly Distribution Empty = new(Array.Empty<FishProb>(), 0);
    public double Total => Fish.Sum(f => f.P);
    public double PFish(uint itemId) => Fish.FirstOrDefault(f => f.Fish.ItemId == itemId)?.P ?? 0;
}

/// <summary>Result of valuing one bait (or mooch) at one spot.</summary>
internal sealed record BaitEval(
    uint BaitId, double EvPerSec, Distribution Dist, double AvgCycle,
    FishInfo? Top, int TopYield, double TopValue);

/// <summary>
/// The expected-value-per-second model: p(f | b) from the observed bait pools, cycle times from the bite windows,
/// value by goal. EV/s(b) = sum p*value / (sum p*cycle + escape*avgCycle).
/// </summary>
internal sealed class BaitEvaluator
{
    /// <summary>
    /// When intuition is active and a bait is listed for an intuition fish, that fish bites at least this often (the
    /// pools were sampled mostly without intuition: 0.5-3.5% for these fish). Measured in our logs of 2026-12-12 to 14:
    /// 12 of 128 casts for green fish under intuition landed it, 1 of 13 for blue ones. It was 0.6, a guess, which
    /// made a chase look like "94% it bites in one intuition" when about a quarter of them did.
    /// </summary>
    public const double IntuitionBiteChance = 0.1;
    public const double CastSeconds = 2.0;
    /// <summary>Missing goal: a catch of a fish missing from the fish log outweighs any points.</summary>
    public const double MissingValue = 10000;
    public const double HookSeconds = 4.0;
    public const double MultiHookSeconds = 5.0;
    public const double UnknownBiteSeconds = 12.0;

    private readonly IFishData data;
    private readonly Availability av;
    private readonly StrategySettings st;

    public BaitEvaluator(IFishData data, Availability av, StrategySettings st)
    {
        this.data = data;
        this.av = av;
        this.st = st;
    }

    public Distribution Distribute(EvalContext c, uint baitOrFish)
    {
        var avail = av.Available(c);
        if (avail.Count == 0) return Distribution.Empty;

        var pool = data.Pool(c.SpotId, baitOrFish);
        Distribution d;
        double sumAvail = 0;
        var raw = new List<(FishInfo F, double N)>();
        double esc = 0;
        if (pool != null)
        {
            foreach (var f in avail)
                if (pool.Catches.TryGetValue(f.ItemId, out var n) && n > 0) { raw.Add((f, n)); sumAvail += n; }
            if (sumAvail > 0)
            {
                double sumAll = 0;
                foreach (var n in pool.Catches.Values) sumAll += n;
                // Escapes are not tied to a fish: scale them by the share of the pool that is available now.
                var escEff = sumAll > 0 ? pool.Escapes * sumAvail / sumAll : 0;
                var total = sumAvail + escEff;
                esc = escEff / total;
                d = new Distribution(raw.Select(r => new FishProb(r.F, r.N / total)).ToArray(), esc);
                return BoostIntuition(c, baitOrFish, d);
            }
        }

        // No usable pool: fish that list this bait share equally, "Best" counts double.
        var listed = avail.Select(f => (F: f, O: Availability.Option(f, baitOrFish))).Where(x => x.O != null).ToArray();
        if (listed.Length == 0) return Distribution.Empty;
        var sum = listed.Sum(x => x.O!.Best ? 2.0 : 1.0);
        d = new Distribution(listed.Select(x => new FishProb(x.F, (x.O!.Best ? 2.0 : 1.0) / sum)).ToArray(), 0);
        return BoostIntuition(c, baitOrFish, d);
    }

    private static Distribution BoostIntuition(EvalContext c, uint bait, Distribution d)
    {
        if (!c.IntuitionActive) return d;
        var boosted = d.Fish.Where(f => f.Fish.NeedsIntuition && c.IntuitionFor(f.Fish) && Availability.Option(f.Fish, bait) != null)
            .OrderByDescending(f => f.P).FirstOrDefault();
        if (boosted == null || boosted.P >= IntuitionBiteChance) return d;
        var scale = (1 - IntuitionBiteChance) / Math.Max(1e-9, 1 - boosted.P);
        var list = d.Fish.Select(f => f == boosted ? f with { P = IntuitionBiteChance } : f with { P = f.P * scale }).ToArray();
        return new Distribution(list, d.Escape * scale);
    }

    /// <summary>Probability that a cast with <paramref name="baitOrFish"/> lands <paramref name="f"/>.</summary>
    public double P(EvalContext c, uint baitOrFish, FishInfo f) => Distribute(c, baitOrFish).PFish(f.ItemId);

    /// <summary>Hook yield the plan assumes for a fish given the GP situation (1 when no multi hook).</summary>
    public int Yield(EvalContext c, FishInfo f)
    {
        if (f.Legendary || f.NeedsIntuition) return 1;
        if (c.Goal == Goal.MissingFish && !c.IsInLog(f.ItemId)) return 1;
        if (c.CanTripleHook && f.TripleHookYield > 1 &&
            (Qualifies(c, f, f.TripleHookYield, st.TripleHookMinValue, 3) || UnknownPointsTriple(c, f)))
            return f.TripleHookYield;
        if (c.CanDoubleHook && f.DoubleHookYield > 1 && Qualifies(c, f, f.DoubleHookYield, st.DoubleHookMinValue, 2))
            return f.DoubleHookYield;
        return 1;
    }

    /// <summary>Fish with estimated points (not learned yet): a yield of 3 is worth the GP, like Leveling.</summary>
    public static bool UnknownPointsTriple(EvalContext c, FishInfo f) =>
        c.Goal != Goal.MissingFish && !f.PointsKnown && f.TripleHookYield >= 3;

    private bool Qualifies(EvalContext c, FishInfo f, int yield, int minValue, int minYieldLeveling) =>
        c.Goal == Goal.Leveling ? yield >= minYieldLeveling : (double)f.Points * yield >= minValue;

    /// <summary>Number of incomplete missions a catch of this fish advances.</summary>
    public int MissionsAdvanced(EvalContext c, FishInfo f) => c.Missions.Count(m => BonusPlanner.Advances(data, m, f));

    /// <summary>Value of one bite of this fish for the goal: points x yield plus the marginal value of the bonus multipliers it advances.</summary>
    public double Value(EvalContext c, FishInfo f, int yield)
    {
        if (c.Goal == Goal.MissingFish && !c.IsInLog(f.ItemId)) return MissingValue;
        var per = (double)f.Points + (c.Goal == Goal.Leveling ? st.LevelingValuePerFish : 0);
        var v = per * yield;
        if (c.UseBonuses) v += BonusPlanner.CatchBonus(data, c, f, yield);
        if (c.TriggerValue > 0 && SpectralTrigger.IsTrigger(f)) v += c.TriggerValue;
        return v;
    }

    public double CycleSeconds(FishInfo f, uint baitOrFish, int yield)
    {
        var bite = Availability.Option(f, baitOrFish)?.Bite?.Mid ?? (float)UnknownBiteSeconds;
        return CastSeconds + bite + (yield > 1 ? MultiHookSeconds : HookSeconds);
    }

    public BaitEval Evaluate(EvalContext c, uint baitOrFish)
    {
        var d = Distribute(c, baitOrFish);
        double num = 0, den = 0, pSum = 0, bestContribution = -1, topValue = 0;
        FishInfo? top = null;
        var topYield = 1;
        foreach (var fp in d.Fish)
        {
            var y = Yield(c, fp.Fish);
            var v = Value(c, fp.Fish, y);
            var cyc = CycleSeconds(fp.Fish, baitOrFish, y);
            num += fp.P * v;
            den += fp.P * cyc;
            pSum += fp.P;
            if (fp.P * v > bestContribution) { bestContribution = fp.P * v; top = fp.Fish; topYield = y; topValue = v; }
        }
        if (pSum <= 0 || den <= 0) return new BaitEval(baitOrFish, 0, d, 0, null, 1, 0);
        var avgCycle = den / pSum;
        den += d.Escape * avgCycle;
        return new BaitEval(baitOrFish, num / den, d, avgCycle, top, topYield, topValue);
    }
}
