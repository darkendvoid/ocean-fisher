using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>
/// A deliberate plan that overrides plain EV bait choice: an intuition chase or a missing-fish hunt.
/// <see cref="Path"/> leads to the fish the next cast should work towards (a requirement fish while
/// <see cref="Building"/> intuition, otherwise the target itself).
/// </summary>
internal sealed record TargetPlan(FishInfo Target, bool Chase, bool Building, CatchPath Path, double TotalSeconds, string Text, string Why)
{
    public PathStep First => Path.First;
}

/// <summary>Chooses intuition chases (blue / green fish) and missing-fish targets, and the next step towards them.</summary>
internal sealed class TargetPlanner
{
    private readonly IFishData data;
    private readonly Availability av;
    private readonly BaitEvaluator ev;
    private readonly PathFinder paths;
    private readonly StrategySettings st;

    public TargetPlanner(IFishData data, Availability av, BaitEvaluator ev, PathFinder paths, StrategySettings st)
    {
        this.data = data;
        this.av = av;
        this.ev = ev;
        this.paths = paths;
        this.st = st;
    }

    /// <summary>A chase must fit in the time left with this much margin (expected times are only averages).</summary>
    public const double SafetyFactor = 1.2;

    /// <summary>Intuition with less than this left is too late to cast for its fish.</summary>
    public const float MinIntuitionSeconds = 4;

    /// <param name="banned">Chase targets given up on (requirements met, but intuition never came).</param>
    public TargetPlan? Plan(FishingSnapshot s, EvalContext c, ISet<uint>? banned = null)
    {
        if (s.Goal == Goal.Leveling) return null;
        if (s.Goal != Goal.MissingFish) return PlanChase(s, c, false, banned);
        // Missing fish first (uncaught intuition fish, then any uncaught fish); with nothing missing: like Points.
        return PlanChase(s, c, true, banned) ?? PlanMissing(s, c) ?? PlanChase(s, c, false, banned);
    }

    private BaitEval? BestEval(FishingSnapshot s, EvalContext c)
    {
        BaitEval? best = null;
        foreach (var b in av.AtSpot(c.SpotId).SelectMany(f => f.Baits).Select(b => b.BaitId).Distinct()
                     .Where(b => s.Inventory.TryGetValue(b, out var n) && n > 0))
        {
            var e = ev.Evaluate(c, b);
            if (best == null || e.EvPerSec > best.EvPerSec) best = e;
        }
        return best;
    }

    /// <summary>
    /// What a chase of <paramref name="total"/> seconds gives up in a spectral current: ordinary fishing during it,
    /// plus the Triple Hooks the remaining time can no longer fit (GP allows about Gp / 700 of them).
    /// </summary>
    private double ForgoneValue(FishingSnapshot s, EvalContext c, double total, double budget)
    {
        var plain = BestEval(s, c with { CanTripleHook = false, CanDoubleHook = false });
        var multi = BestEval(s, c);
        var forgone = (plain?.EvPerSec ?? 0) * total;
        if (multi != null && plain != null && c.CanTripleHook && multi.AvgCycle > 0)
        {
            var gainPerCast = Math.Max(0, multi.EvPerSec - plain.EvPerSec) * multi.AvgCycle;
            var tripleHooks = s.Gp / (double)FishingIds.TripleHookGp;
            var castsAfter = Math.Max(0, budget - total) / multi.AvgCycle;
            forgone += Math.Max(0, tripleHooks - castsAfter) * gainPerCast;
        }
        return forgone;
    }

    /// <summary>Points-style wish for an intuition fish: blue in a spectral current, green in normal water.</summary>
    private bool Wanted(FishingSnapshot s, FishInfo f)
    {
        if (f.Legendary) return s.Spectral && st.ChaseBlueFishInPointsMode;
        // Starting a chase late isn't worth it; once its intuition is up, the time left is all that matters.
        if (f.Stars == 4) return !s.Spectral && (s.IntuitionActive || s.SecondsLeftInZone >= 90);
        return false;
    }

    private TargetPlan? PlanChase(FishingSnapshot s, EvalContext c, bool uncaughtOnly, ISet<uint>? banned)
    {
        // A chase given up on (requirements counted as met, no intuition came) is back once its intuition does come.
        var candidates = av.IntuitionFish(c)
            .Where(f => !(banned?.Contains(f.ItemId) ?? false) || s.IntuitionActive && c.IntuitionFor(f))
            .Where(f => uncaughtOnly ? !s.IsInFishLog(f.ItemId) : Wanted(s, f))
            .OrderBy(f => s.IsInFishLog(f.ItemId) ? 1 : 0)
            .ThenByDescending(f => f.Points)
            .ToArray();
        // Intuition is up: only the fish whose requirement earned it can be chased (two Shoshitsuki give Glass
        // Dragon's intuition, not Mizuhiki's). When we didn't see it being earned, any candidate may be the one.
        if (s.IntuitionActive) candidates = candidates.Where(c.IntuitionFor).ToArray();
        if (candidates.Length == 0) return null;

        var budget = s.Spectral ? s.SecondsLeftInSpectral : s.SecondsLeftInZone;
        var active = c.WithIntuition();

        foreach (var f in candidates)
        {
            var targetPath = paths.Find(s, active, f);
            if (targetPath == null) continue;
            var uncaught = !s.IsInFishLog(f.ItemId);
            var kind = (f.Legendary ? "blue " : "") + (uncaught && s.Goal == Goal.MissingFish ? "missing fish" : "fish");

            if (s.IntuitionActive)
            {
                if (s.IntuitionSecondsLeft < MinIntuitionSeconds) continue;
                return new TargetPlan(f, true, false, targetPath, targetPath.Seconds,
                    $"Chase {f.Name} ({Via(targetPath)})",
                    $"Intuition active: going for {kind} {f.Name} {Via(targetPath)}");
            }

            var exclude = f.Baits.Select(b => b.BaitId).Where(b => !FishingIds.IsOceanBait(b)).ToHashSet();
            // Expected time: every catch costs cycle / p of its path (bite odds included), plus the target's own cast.
            var total = targetPath.Seconds;
            var requirementValue = 0.0;
            CatchPath? first = null;
            var needs = new List<string>();
            var ok = true;
            foreach (var r in f.Intuition)
            {
                var have = s.CaughtThisStop.TryGetValue(r.ItemId, out var n) ? n : 0;
                var remaining = r.Count - have;
                if (remaining <= 0) continue;
                var rf = data.Fish(r.ItemId);
                var rp = rf == null ? null : paths.Find(s, c, rf, exclude) ?? paths.Find(s, c, rf);
                if (rp == null) { ok = false; break; }
                total += remaining * rp.Seconds;
                requirementValue += remaining * ev.Value(c, rf!, 1);
                first ??= rp;
                needs.Add($"{rf!.Name} {have}/{r.Count}");
            }
            if (!ok || total * SafetyFactor > budget) continue;
            // Points mode in a spectral current: the chase gives up Triple Hooks, so it must be worth more.
            if (ok && s.Spectral && s.Goal != Goal.MissingFish && !uncaughtOnly)
            {
                var chaseValue = ev.Value(c.WithIntuition(), f, 1) + requirementValue;
                if (chaseValue < ForgoneValue(s, c, total, budget)) continue;
            }
            if (first == null) first = targetPath;   // requirements met, intuition not (yet) reported: just fish for it

            return new TargetPlan(f, true, needs.Count > 0, first, total,
                needs.Count > 0 ? $"Chase {f.Name}: {string.Join(", ", needs)} ({Via(first)})" : $"Chase {f.Name} ({Via(first)})",
                $"Chasing {kind} {f.Name}: {(needs.Count > 0 ? "needs " + string.Join(", ", needs) : "intuition earned, waiting for it")}; about {total:0} s of fishing, {budget:0} s left");
        }
        return null;
    }

    private TargetPlan? PlanMissing(FishingSnapshot s, EvalContext c)
    {
        TargetPlan? best = null;
        foreach (var f in av.Available(c))
        {
            if (s.IsInFishLog(f.ItemId)) continue;
            // Its intuition is all but over: a cast now can't land it (Sabaton, 12:00 voyage of 2026-12-13).
            if (f.NeedsIntuition && s.IntuitionSecondsLeft < MinIntuitionSeconds) continue;
            var p = paths.Find(s, c, f);
            if (p == null) continue;
            if (best != null && p.Seconds >= best.TotalSeconds) continue;
            best = new TargetPlan(f, false, false, p, p.Seconds,
                $"Missing {f.Name} ({Via(p)})",
                $"{f.Name} is not in the fish log: {Via(p)} (~{p.Seconds:0} s per catch)");
        }
        return best;
    }

    /// <summary>"Krill" or "Ragworm (Captain's Pen) > mooch Cieldalaes Roosterfish > mooch Akupara".</summary>
    public static string Via(CatchPath p)
    {
        var parts = new List<string>();
        for (var i = 0; i < p.Steps.Count; i++)
        {
            var step = p.Steps[i];
            if (step.IsMooch) parts.Add("mooch " + step.Catch.Name);
            else parts.Add(FishingIds.BaitName(step.BaitOrFishId) + (p.Steps.Count > 1 ? $" ({step.Catch.Name})" : ""));
        }
        return string.Join(" > ", parts);
    }
}
