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

    private readonly Dictionary<uint, string> verdicts = new();

    /// <summary>
    /// With intuition up: why each intuition fish of the last <see cref="Plan"/> was not chased (item id → reason; the
    /// first reason found wins). A fish with no entry was chased, or was not a candidate at all.
    /// </summary>
    public IReadOnlyDictionary<uint, string> Verdicts => verdicts;

    private void Verdict(FishInfo f, string why) => verdicts.TryAdd(f.ItemId, why);

    /// <summary>A chase must fit in the time left with this much margin (expected times are only averages).</summary>
    public const double SafetyFactor = 1.2;
    /// <summary>
    /// Missing mode: a chase whose usual time doesn't fit still goes ahead while it has this much chance of earning the
    /// intuition, and having its try, in the time left (missing fish come first; the try itself has the same odds
    /// whenever it comes, about a third for a green fish and a tenth for a blue one). Stop 1 of the 02:00 voyage of
    /// 2026-12-14 fished for points for its last 218 s with Frolicsome Fish (3 Rhotano Dahlia, about 338 s) missing.
    /// </summary>
    public const double MinMissingChance = 0.1;

    /// <summary>Intuition with less than this left is too late to cast for its fish.</summary>
    public const float MinIntuitionSeconds = 4;

    /// <summary>
    /// Whether the intuition left can still take <paramref name="p"/>. The fish must bite while it is up (when it ends
    /// the game says the fish swims away, so a line already out can't catch it): one cast for each step before the
    /// target's (a mooch chain: the fish to mooch first), then the earliest the target bites, plus a second to cast.
    /// The water must last as well: the current for a fish of the current, the stop otherwise (Glass Dragon cast for
    /// through a mooch with 2 s of current left, 16:00 voyage of 2026-12-13).
    /// </summary>
    /// <param name="lineOut">The line is already in the water, cast with this bait or fish: when that cast is a step
    /// of <paramref name="p"/>, only the steps after it are still to come (its own catch is to be landed first).</param>
    /// <param name="chum">A fresh cast will go out under Chum: its first fish bites sooner (<see cref="FishingIds.ChumBite"/>).</param>
    public static bool IntuitionLasts(FishingSnapshot s, CatchPath p, uint? lineOut = null, bool chum = false) =>
        IntuitionLasts(s, p, lineOut, chum, out _, out _);

    /// <param name="left">Seconds the intuition and the water have left.</param>
    /// <param name="need">Seconds the chase takes (the intuition's minimum is not in it).</param>
    public static bool IntuitionLasts(FishingSnapshot s, CatchPath p, uint? lineOut, bool chum, out double left, out double need)
    {
        need = 0;
        left = Math.Min(s.IntuitionSecondsLeft, s.Spectral ? s.SecondsLeftInSpectral : s.SecondsLeftInZone);
        var from = 0;
        var landing = 0.0;
        if (lineOut is { } cast)
        {
            var i = -1;
            for (var k = p.Steps.Count - 1; k >= 0; k--)
                if (p.Steps[k].BaitOrFishId == cast) { i = k; break; }
            if (i == p.Steps.Count - 1) return left > 0;   // the target's own cast: it's up to the bite
            if (i >= 0)
            {
                from = i + 1;
                var step = p.Steps[i];
                landing = Math.Max(0, step.Cycle - (Availability.Option(step.Catch, step.BaitOrFishId)?.Bite?.Min ?? 0));
            }
        }
        var lead = landing + p.Steps.Skip(from).Take(Math.Max(0, p.Steps.Count - 1 - from)).Sum(x => x.Cycle);
        var earliest = EarliestBite(p);
        if (chum && lineOut == null && !p.First.IsMooch)
        {
            if (!s.ChumActive) left -= FishingIds.ChumUseSeconds;   // Chum is used first, then the cast
            if (p.Steps.Count == 1) earliest = FishingIds.ChumBite(earliest);
            else if (Availability.Option(p.First.Catch, p.First.BaitOrFishId)?.Bite?.Mid is { } mid) lead -= mid - FishingIds.ChumBite(mid);
        }
        need = lead + earliest + CastSeconds;
        return left >= (lineOut == null ? Math.Max(MinIntuitionSeconds, need) : need);
    }

    /// <summary>The next cast for an intuition fish will be under Chum: it is up, or the engine will use it (see StrategyEngine.Chum).</summary>
    private bool ChumAhead(FishingSnapshot s) => s.ChumActive || GpPlanner.ChumUsable(s, st, FishingIds.SurfaceSlapGp);

    /// <summary>
    /// Seconds a cast under intuition takes when it isn't the fish: another fish bites and is let go, or the line is
    /// reeled in past the fish's window. Logs of 2026-12-12 to 14: 83 such casts averaged 13.0 s (median 11.6).
    /// </summary>
    public const double IntuitionMissSeconds = 13;

    /// <summary>About how long after the cast is started the line is in and the bite timer runs.</summary>
    private const double CastSeconds = 1;

    /// <summary>The earliest the target bites on its own cast (0 when the data has no window).</summary>
    private static double EarliestBite(CatchPath p) => Availability.Option(p.Last.Catch, p.Last.BaitOrFishId)?.Bite?.Min ?? 0;

    /// <summary>
    /// One intuition's try at its fish: the chance it lands it, and the expected seconds spent fishing in it. A short
    /// intuition (15 s in a spectral current) leaves time for one or two casts, so the fish may not bite in it; an
    /// unknown length (0) is taken as long enough for as many casts as the fish needs.
    /// </summary>
    /// <param name="target">The target's path with intuition up.</param>
    /// <param name="f">The target.</param>
    /// <param name="moochable">Chance a fish caught to mooch can be mooched (its size, Mooch II, Makeshift Bait).</param>
    public static (double Chance, double Seconds) IntuitionTry(CatchPath target, FishInfo f, double moochable)
    {
        // The last catch of the requirement is the fish to mooch (Akupara: the second Cieldalaes Roosterfish gives
        // the intuition and is mooched at once): the try is that one mooch.
        if (target.Steps.Count >= 2 && target.Last.IsMooch && f.Intuition.Any(r => r.ItemId == target.Last.BaitOrFishId))
            return (Math.Clamp(moochable * target.Last.P, 0, 1), target.Last.Cycle);
        var intuitionSeconds = f.IntuitionSeconds;
        var cycle = target.CycleSeconds;
        if (cycle <= 0 || double.IsInfinity(target.Seconds)) return (0, double.PositiveInfinity);
        var p = Math.Clamp(cycle / target.Seconds, 1e-6, 1);
        if (intuitionSeconds <= 0) return (1, target.Seconds);
        // A cast that gets another fish is let go at once (or reeled in): it costs a miss, not a landing. A mooch chain
        // misses on its first cast or its mooch, so it keeps the chain's own cycle.
        var miss = target.Steps.Count == 1 ? Math.Min(cycle, IntuitionMissSeconds) : cycle;
        // Casts that can still get a bite in before the intuition ends (the first always can: it starts with it).
        var window = intuitionSeconds - EarliestBite(target) - CastSeconds;
        var tries = Math.Max(1, Math.Floor(Math.Max(0, window) / miss) + 1);
        var chance = 1 - Math.Pow(1 - p, tries);
        // Casts until it bites, at most the tries that fit: E[min(N, tries)] = chance / p, the one that lands it
        // (chance of it) a full cycle, the rest misses.
        var casts = chance / p;
        return (chance, (casts - chance) * miss + chance * cycle);
    }

    /// <param name="banned">Chase targets given up on (requirements met, but intuition never came).</param>
    /// <param name="lineOut">The bait or fish the line in the water was cast with (at a bite, or deciding whether to
    /// reel in): a chase under intuition is then judged from that cast, not from a new one.</param>
    public TargetPlan? Plan(FishingSnapshot s, EvalContext c, ISet<uint>? banned = null, uint? lineOut = null)
    {
        verdicts.Clear();
        if (s.Goal == Goal.Leveling) return null;
        if (s.Goal != Goal.MissingFish) return PlanChase(s, c, false, banned, lineOut);
        // Missing fish first (uncaught intuition fish, then any uncaught fish, then an intuition fish whose chase may not
        // fit the time left but has a fair chance); with nothing missing: like Points.
        return PlanChase(s, c, true, banned, lineOut) ?? PlanMissing(s, c, lineOut) ??
               PlanChase(s, c, true, banned, lineOut, longShot: true) ?? PlanChase(s, c, false, banned, lineOut);
    }

    /// <summary>
    /// Missing goal, normal water: a missing fish of this stop's current (it bites there at this time of day, and the bag
    /// has what it takes). Starting the current is the only way to it, so the fish that may start it is worth as much as
    /// a missing fish here (10:00 voyage of 2026-12-19: Coral Manta in the Southern Strait of Merlthor's current, while
    /// the casts went to La Noscean Jelly for points).
    /// </summary>
    /// <param name="spectral">The context of the current (its spot, intuition not up).</param>
    public FishInfo? MissingInCurrent(FishingSnapshot s, EvalContext spectral)
    {
        if (s.Goal != Goal.MissingFish) return null;
        var active = spectral.WithIntuition();
        return av.Available(spectral).Concat(av.IntuitionFish(spectral))
            .Where(f => !s.IsInFishLog(f.ItemId))
            .FirstOrDefault(f => paths.Find(s, f.NeedsIntuition ? active : spectral, f) != null);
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

    /// <summary>
    /// Points-style wish for an intuition fish: blue in a spectral current, green in normal water. A green chase waits
    /// until the stop's current has come or can't any more: until then normal water is for the fish that may start it
    /// (a chase on other bait gives that up; One River stop 3 of 2026-12-13 chased two fish, got no current, 464 points).
    /// </summary>
    private bool Wanted(FishingSnapshot s, EvalContext c, FishInfo f)
    {
        // The game's intuition for a missing fish at a time its data says it can't bite: tested in any mode.
        if (c.IntuitionTimeTest(f)) return true;
        if (f.Legendary) return s.Spectral && st.ChaseBlueFishInPointsMode;
        if (f.Stars != 4 || s.Spectral) return false;
        // Once its intuition is up, the time left is all that matters.
        if (s.IntuitionActive) return true;
        // Starting a chase late isn't worth it.
        return s.SecondsLeftInZone >= 90 && !(SpectralTrigger.WindowOpen(s, st) && SpectralTrigger.Available(av, c));
    }

    private TargetPlan? PlanChase(FishingSnapshot s, EvalContext c, bool uncaughtOnly, ISet<uint>? banned, uint? lineOut, bool longShot = false)
    {
        // A chase given up on (requirements counted as met, no intuition came) is back once its intuition does come.
        var all = av.IntuitionFish(c);
        var candidates = all
            .Where(f => !(banned?.Contains(f.ItemId) ?? false) || s.IntuitionActive && c.IntuitionFor(f))
            .Where(f => uncaughtOnly ? !s.IsInFishLog(f.ItemId) : Wanted(s, c, f))
            .OrderBy(f => c.IntuitionTimeTest(f) ? 0 : 1)
            .ThenBy(f => s.IsInFishLog(f.ItemId) ? 1 : 0)
            .ThenByDescending(f => f.Points)
            .ToArray();
        if (s.IntuitionActive)
        {
            // A pass for missing fish says nothing of the others: the points pass that follows does.
            if (!uncaughtOnly)
                foreach (var f in all.Where(f => c.IntuitionEarnedFor(f) && !candidates.Contains(f)))
                    Verdict(f, banned?.Contains(f.ItemId) == true ? "given up on after its intuition never came"
                        : f.Legendary && !st.ChaseBlueFishInPointsMode ? "blue fish are off in points mode" : "not wanted in points mode");
            // Intuition is up: only the fish whose requirement earned it can be chased (two Shoshitsuki give Glass
            // Dragon's intuition, not Mizuhiki's). When we didn't see it being earned, any candidate may be the one.
            foreach (var f in candidates.Where(f => c.IntuitionEarnedFor(f) && !c.IntuitionFor(f)))
                Verdict(f, $"too little time left: its earliest bite no longer fits the intuition ({s.IntuitionSecondsLeft:0} s left)");
            candidates = candidates.Where(c.IntuitionFor).ToArray();
        }
        if (candidates.Length == 0) return null;

        var budget = s.Spectral ? s.SecondsLeftInSpectral : s.SecondsLeftInZone;
        var active = c.WithIntuition();

        foreach (var f in candidates)
        {
            var targetPath = paths.Find(s, active, f);
            if (targetPath == null)
            {
                if (s.IntuitionActive) Verdict(f, "no bait for it: " + NoBaitFor(s, f));
                continue;
            }
            var uncaught = !s.IsInFishLog(f.ItemId);
            var kind = (f.Legendary ? "blue " : "") + (uncaught && (s.Goal == Goal.MissingFish || c.IntuitionTimeTest(f)) ? "missing fish" : "fish");

            if (s.IntuitionActive)
            {
                var chum = ChumAhead(s);
                if (!IntuitionLasts(s, targetPath, lineOut, chum, out var left, out var need))
                {
                    Verdict(f, $"too little time left: needs about {Math.Max(need, MinIntuitionSeconds):0} s{(chum ? " even under Chum" : "")}, has {left:0} s");
                    continue;
                }
                return new TargetPlan(f, true, false, targetPath, targetPath.Seconds,
                    $"Chase {f.Name} ({Via(targetPath)})",
                    $"Intuition active: going for {kind} {f.Name} {Via(targetPath)}");
            }

            var exclude = f.Baits.Select(b => b.BaitId).Where(b => !FishingIds.IsOceanBait(b)).ToHashSet();
            // Expected time: every catch costs cycle / p of its path (bite odds included), then the intuition's try at
            // the target. A try that misses means earning the intuition again from the start (the counts start over).
            var (tryChance, trySeconds) = IntuitionTry(targetPath, f, MoochPlanner.MoochableChance(s, st));
            if (tryChance <= 0) continue;
            var requirements = 0.0;      // what is still needed
            var allRequirements = 0.0;   // all of it, for another try
            var requirementValue = 0.0;
            CatchPath? first = null;
            var needs = new List<string>();
            var remainingCatches = 0;
            var ok = true;
            foreach (var r in f.Intuition)
            {
                var have = s.CaughtThisStop.TryGetValue(r.ItemId, out var n) ? n : 0;
                var remaining = Math.Max(0, r.Count - have);
                var rf = data.Fish(r.ItemId);
                var rp = rf == null ? null : paths.Find(s, c, rf, exclude) ?? paths.Find(s, c, rf);
                if (rp == null) { ok = false; break; }
                allRequirements += r.Count * rp.Seconds;
                if (remaining == 0) continue;
                requirements += remaining * rp.Seconds;
                remainingCatches += remaining;
                requirementValue += remaining * ev.Value(c, rf!, 1);
                first ??= rp;
                needs.Add($"{rf!.Name} {have}/{r.Count}");
            }
            if (!ok) continue;
            // This try must fit; further tries only add to the odds when time is left for them.
            var total = requirements + trySeconds;
            double? inTime = null;
            if (total * SafetyFactor > budget)
            {
                // A missing fish comes first: still worth going for while it may land in the time left.
                if (!(longShot && uncaughtOnly && uncaught)) continue;
                inTime = ChanceInTime(requirements, remainingCatches, trySeconds, budget);
                if (inTime < MinMissingChance) continue;
            }
            var retry = allRequirements + trySeconds;
            var tries = 1 + (retry > 0 ? Math.Floor(Math.Max(0, budget / SafetyFactor - total) / retry) : 0);
            var landChance = 1 - Math.Pow(1 - tryChance, tries);
            var expected = tryChance >= 1 ? total : total + (1 - tryChance) / tryChance * retry;
            // Points mode in a spectral current: the chase gives up Triple Hooks, so it must be worth more, counting
            // the chance it doesn't land the fish in the time there is.
            if (s.Spectral && s.Goal != Goal.MissingFish && !uncaughtOnly)
            {
                var chaseValue = landChance * ev.Value(c.WithIntuition(), f, 1) + requirementValue;
                if (chaseValue < ForgoneValue(s, c, Math.Min(expected, budget), budget)) continue;
            }
            if (first == null) first = targetPath;   // requirements met, intuition not (yet) reported: just fish for it

            var odds = (inTime is { } chance ? $", {chance:P0} the intuition comes in the time left" : "") +
                       (tryChance < 0.95 ? $", {tryChance:P0} it bites in one intuition" : "");
            return new TargetPlan(f, true, needs.Count > 0, first, total,
                needs.Count > 0 ? $"Chase {f.Name}: {string.Join(", ", needs)} ({Via(first)})" : $"Chase {f.Name} ({Via(first)})",
                $"Chasing {kind} {f.Name}: {(needs.Count > 0 ? "needs " + string.Join(", ", needs) : "intuition earned, waiting for it")}; about {total:0} s of fishing{odds}, {budget:0} s left");
        }
        return null;
    }

    /// <summary>
    /// The chance <paramref name="catches"/> catches (about <paramref name="seconds"/> in all, each a wait that runs out
    /// at random) and then the try (<paramref name="trySeconds"/>) are done within <paramref name="budget"/> s.
    /// </summary>
    internal static double ChanceInTime(double seconds, int catches, double trySeconds, double budget)
    {
        var room = budget - trySeconds;
        if (room <= 0) return 0;
        if (catches <= 0 || seconds <= 0) return 1;
        var x = room / (seconds / catches);
        double term = 1, sum = 1;
        for (var i = 1; i < catches; i++)
        {
            term *= x / i;
            sum += term;
        }
        return Math.Clamp(1 - Math.Exp(-x) * sum, 0, 1);
    }

    private TargetPlan? PlanMissing(FishingSnapshot s, EvalContext c, uint? lineOut)
    {
        TargetPlan? best = null;
        foreach (var f in av.Available(c))
        {
            if (s.IsInFishLog(f.ItemId)) continue;
            var p = paths.Find(s, c, f);
            if (p == null) continue;
            // Its intuition is all but over: a cast now can't land it (Sabaton, 12:00 voyage of 2026-12-13).
            if (f.NeedsIntuition && !IntuitionLasts(s, p, lineOut, ChumAhead(s))) continue;
            if (best != null && p.Seconds >= best.TotalSeconds) continue;
            best = new TargetPlan(f, false, false, p, p.Seconds,
                $"Missing {f.Name} ({Via(p)})",
                $"{f.Name} is not in the fish log: {Via(p)} (~{p.Seconds:0} s per catch)");
        }
        return best;
    }

    /// <summary>The baits the fish bites on, and which of them the bag lacks.</summary>
    private static string NoBaitFor(FishingSnapshot s, FishInfo f)
    {
        var baits = f.Baits.Select(b => b.BaitId).Distinct().ToArray();
        if (baits.Length == 0) return "it takes a mooch only";
        return string.Join(", ", baits.Select(b => FishingIds.BaitName(b) + (s.Inventory.TryGetValue(b, out var n) && n > 0 ? "" : " (none in the bags)")));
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
