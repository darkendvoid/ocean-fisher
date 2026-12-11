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

    public TargetPlan? Plan(FishingSnapshot s, EvalContext c)
    {
        if (s.Goal == Goal.Leveling) return null;
        if (s.Goal != Goal.MissingFish) return PlanChase(s, c, false);
        // Missing fish first (uncaught intuition fish, then any uncaught fish); with nothing missing: like Points.
        return PlanChase(s, c, true) ?? PlanMissing(s, c) ?? PlanChase(s, c, false);
    }

    /// <summary>Points-style wish for an intuition fish: blue in a spectral current, green in normal water.</summary>
    private bool Wanted(FishingSnapshot s, FishInfo f)
    {
        if (f.Legendary) return s.Spectral && st.ChaseBlueFishInPointsMode;
        if (f.Stars == 4) return !s.Spectral && s.SecondsLeftInZone >= 90;
        return false;
    }

    private TargetPlan? PlanChase(FishingSnapshot s, EvalContext c, bool uncaughtOnly)
    {
        var candidates = av.IntuitionFish(c)
            .Where(f => uncaughtOnly ? !s.IsInFishLog(f.ItemId) : Wanted(s, f))
            .OrderBy(f => s.IsInFishLog(f.ItemId) ? 1 : 0)
            .ThenByDescending(f => f.Points)
            .ToArray();
        if (candidates.Length == 0) return null;

        var budget = s.Spectral && s.SecondsLeftInSpectral > 0 ? s.SecondsLeftInSpectral : s.SecondsLeftInZone;
        var active = c.WithIntuition();

        foreach (var f in candidates)
        {
            var targetPath = paths.Find(s, active, f);
            if (targetPath == null) continue;
            var uncaught = !s.IsInFishLog(f.ItemId);
            var kind = (f.Legendary ? "blue " : "") + (uncaught && s.Goal == Goal.MissingFish ? "missing fish" : "fish");

            if (s.IntuitionActive)
            {
                if (s.IntuitionSecondsLeft < 4) continue;
                return new TargetPlan(f, true, false, targetPath, targetPath.Seconds,
                    $"Chase {f.Name} ({Via(targetPath)})",
                    $"Intuition active: going for {kind} {f.Name} {Via(targetPath)}");
            }

            var exclude = f.Baits.Select(b => b.BaitId).Where(b => !FishingIds.IsOceanBait(b)).ToHashSet();
            var total = targetPath.CycleSeconds;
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
                total += remaining * rp.CycleSeconds;
                first ??= rp;
                needs.Add($"{rf!.Name} {have}/{r.Count}");
            }
            if (!ok || total > budget) continue;
            if (first == null) first = targetPath;   // requirements met, intuition not (yet) reported: just fish for it

            return new TargetPlan(f, true, needs.Count > 0, first, total,
                needs.Count > 0 ? $"Chase {f.Name}: {string.Join(", ", needs)} ({Via(first)})" : $"Chase {f.Name} ({Via(first)})",
                $"Chasing {kind} {f.Name}: needs {string.Join(", ", needs)}; about {total:0} s of fishing, {budget:0} s left");
        }
        return null;
    }

    private TargetPlan? PlanMissing(FishingSnapshot s, EvalContext c)
    {
        TargetPlan? best = null;
        foreach (var f in av.Available(c))
        {
            if (s.IsInFishLog(f.ItemId)) continue;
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
