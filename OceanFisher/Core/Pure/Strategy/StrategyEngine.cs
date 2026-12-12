using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>
/// The fishing brain (DESIGN.md section 5). Pure and stateless: every call recomputes from the snapshot.
/// Classes: <see cref="Availability"/> (what can bite), <see cref="BaitEvaluator"/> (EV/s per bait),
/// <see cref="PathFinder"/> and <see cref="TargetPlanner"/> (chases, missing fish, mooch chains),
/// <see cref="HookAdvisor"/> (on bite), <see cref="GpPlanner"/> (Thaliak, cordials, reserve).
/// </summary>
public sealed class StrategyEngine : IFishingStrategy
{
    private readonly IFishData data;
    private readonly StrategySettings st;
    private readonly Availability av;
    private readonly BaitEvaluator ev;
    private readonly PathFinder paths;
    private readonly TargetPlanner targets;
    private readonly HookAdvisor hooks;

    public StrategyEngine(IFishData data, StrategySettings? settings = null)
    {
        this.data = data;
        st = settings ?? new StrategySettings();
        av = new Availability(data);
        ev = new BaitEvaluator(data, av, st);
        paths = new PathFinder(data, ev);
        targets = new TargetPlanner(data, av, ev, paths, st);
        hooks = new HookAdvisor(data, av, ev, st);
    }

    private sealed record Decision(FishingAction Action, string Plan, uint? StalledTarget = null);

    // The only state: a chase whose requirements are met but whose intuition never came is given up after 2 casts.
    private (int Stop, uint Spot, uint Target, int Casts) stall;
    private (int Stop, uint Spot) bannedKey;
    private readonly HashSet<uint> banned = new();
    private const int StallCasts = 2;

    private TargetPlan? PlanFor(FishingSnapshot s, EvalContext c)
    {
        if (bannedKey != (s.Stop.Index, c.SpotId)) return targets.Plan(s, c);
        return targets.Plan(s, c, banned);
    }

    public FishingAction NextAction(FishingSnapshot s)
    {
        var key = (s.Stop.Index, SpotOf(s));
        if (bannedKey != key) { banned.Clear(); bannedKey = key; stall = default; }
        var d = Decide(s);
        if (d.StalledTarget is { } t)
        {
            if (stall.Target == t && stall.Stop == key.Item1 && stall.Spot == key.Item2)
            {
                if (stall.Casts >= StallCasts)
                {
                    banned.Add(t);
                    stall = default;
                    return Decide(s).Action;
                }
                if (d.Action is Cast) stall.Casts++;
            }
            else stall = (key.Item1, key.Item2, t, d.Action is Cast ? 1 : 0);
        }
        else stall = default;
        return d.Action;
    }

    private static uint SpotOf(FishingSnapshot s) => s.Spectral ? s.Stop.SpectralSpotId : s.Stop.MainSpotId;

    public string Describe(FishingSnapshot s)
    {
        var d = Decide(s);
        var left = s.Spectral ? s.SecondsLeftInSpectral : s.SecondsLeftInZone;
        var t = TimeSpan.FromSeconds(Math.Max(0, Math.Round(left)));
        return $"{(s.Spectral ? "Spectral" : "Normal")} · {d.Plan} · {(int)t.TotalMinutes}:{t.Seconds:00} left";
    }

    // ------------------------------------------------------------------------------------------------ NextAction

    private Decision Decide(FishingSnapshot s)
    {
        if (s.SecondsLeftInZone < st.MinCastSeconds)
        {
            var why = $"Stop ends in {Math.Max(0, s.SecondsLeftInZone):0} s: no more casts until the next stop";
            return new Decision(new WaitAction(why), "zone ending");
        }

        var core = DecideFishing(s);
        if (GpPlanner.Upkeep(s, st) is { } upkeep) return core with { Action = upkeep };
        return core;
    }

    private Decision DecideFishing(FishingSnapshot s)
    {
        var c = EvalContext.From(s, st);

        if (s.IdenticalCastActive)
            return new Decision(new Cast("Identical Cast active: same bait, next catch is the last fish"),
                "Identical Cast → " + (LastFish(s)?.Name ?? "last catch"));

        var plan = PlanFor(s, c);

        // 1b. Surface Slap a fish that keeps getting in the way of the intuition fish.
        if (SurfaceSlap(s, c, plan) is { } slap) return slap;

        // 1c. Identical Cast on an intuition requirement that still needs more of the fish just landed.
        if (IdenticalCastForIntuition(s, plan) is { } repeat) return repeat;

        // 2. Mooch: towards a target, or when mooching beats the best bait.
        if (plan is { First.IsMooch: true } && CanMooch(s))
            return new Decision(MoochAction(s, plan.Why), plan.Text);

        BaitChoice? best = ChooseBait(s, c);
        if (plan == null && CanMooch(s) && s.LastCatch is { } last)
        {
            var m = ev.Evaluate(c, FishingIds.Norm(last));
            if (m.Top != null && (best == null || m.EvPerSec > best.Eval.EvPerSec))
            {
                var name = data.Fish(FishingIds.Norm(last))?.Name ?? "the last catch";
                return new Decision(
                    MoochAction(s, $"Mooch {name}: {m.EvPerSec:0.0} points/s vs {(best == null ? "no bait" : best.Eval.EvPerSec.ToString("0.0"))} with a bait" +
                                   $" ({m.Top.Name} {m.Top.Points}x{m.TopYield})"),
                    $"mooch {name} → {m.Top.Name}");
            }
        }

        // 3. Identical Cast on a high-value spectral catch.
        if (plan == null && IdenticalCast(s) is { } ic) return ic;

        // 4. Chase / missing target: cast with the bait the plan wants.
        if (plan != null && !plan.First.IsMooch)
            return new Decision(CastWith(s, plan.First.BaitOrFishId, plan.Why), plan.Text,
                plan.Chase && !plan.Building && !s.IntuitionActive ? plan.Target.ItemId : null);

        // 7. Best EV bait.
        if (best == null)
        {
            var any = BaitCandidates(s, c).Count == 0;
            return new Decision(new WaitAction(any ? "Out of bait" : "No fish can bite right now with the baits in the bag"),
                "out of bait");
        }
        return new Decision(CastWith(s, best.Bait, best.Why), best.Plan);
    }

    /// <summary>
    /// With Fisher's Intuition up and a catch that isn't the target, Surface Slap it when it is a likely bite with the
    /// bait about to be cast: it then stops biting, and the target's share of bites grows for the rest of the window.
    /// </summary>
    private Decision? SurfaceSlap(FishingSnapshot s, EvalContext c, TargetPlan? plan)
    {
        if (!s.IntuitionActive || plan is not { Chase: true, Building: false } || plan.First.IsMooch) return null;
        if (!s.CanSurfaceSlap || s.SurfaceSlapActive || !s.UsableActions.Contains(FishingIds.SurfaceSlap) || s.Gp < FishingIds.SurfaceSlapGp) return null;
        if (LastFish(s) is not { } last || last.ItemId == plan.Target.ItemId) return null;
        // Its share of the bait's bites leaving the intuition fish out (the intuition boost would hide how often it bites).
        var p = ev.P(c with { IntuitionActive = false, IntuitionEarnedBy = null }, plan.First.BaitOrFishId, last);
        if (p < SurfaceSlapMinShare) return null;
        return new Decision(new UseFishingAction(FishingIds.SurfaceSlap,
                $"Surface Slap {last.Name} ({p:P0} of bites) while going for {plan.Target.Name}"),
            $"Surface Slap {last.Name}");
    }

    /// <summary>
    /// Building intuition and the fish just landed is the requirement still short (e.g. 1 of 3 Shoshitsuki): Identical
    /// Cast makes the next bite that fish again, so the requirement costs one cast instead of cycle / p. Only for a fish
    /// caught straight off the bait still on the line (a mooched fish can't be repeated with the bait).
    /// </summary>
    private Decision? IdenticalCastForIntuition(FishingSnapshot s, TargetPlan? plan)
    {
        if (!st.UseIdenticalCast || plan is not { Chase: true, Building: true } || plan.Path.Steps.Count != 1) return null;
        var step = plan.First;
        if (step.IsMooch || s.CurrentBait != step.BaitOrFishId) return null;
        if (!s.CanIdenticalCast || !s.UsableActions.Contains(FishingIds.IdenticalCast) || s.Gp < FishingIds.IdenticalCastGp) return null;
        if (LastFish(s) is not { } last || last.ItemId != step.Catch.ItemId) return null;
        var need = plan.Target.Intuition.FirstOrDefault(r => r.ItemId == last.ItemId);
        if (need == null) return null;
        var have = s.CaughtThisStop.TryGetValue(last.ItemId, out var n) ? n : 0;
        if (have >= need.Count) return null;
        // Worth 350 GP only when it saves real time: without it the next one takes cycle / p on average.
        var saved = step.Seconds - step.Cycle;
        if (saved < IdenticalCastMinSaving) return null;
        return new Decision(new UseFishingAction(FishingIds.IdenticalCast,
                $"Identical Cast: {last.Name} {have}/{need.Count} for {plan.Target.Name}'s intuition (saves about {saved:0} s, {step.P:P0} of bites otherwise)"),
            $"Identical Cast → {last.Name} {have + 1}/{need.Count}");
    }

    /// <summary>Seconds an Identical Cast on an intuition requirement must save on average to be worth its GP.</summary>
    private const double IdenticalCastMinSaving = 8;

    /// <summary>Share of bites (with the planned bait) a caught fish needs before Surface Slap is worth its 200 GP.</summary>
    private const double SurfaceSlapMinShare = 0.08;

    private bool CanMooch(FishingSnapshot s) => s.LastCatch != null && !s.IdenticalCastActive && (s.CanMooch || s.CanMooch2);

    private static FishingAction MoochAction(FishingSnapshot s, string why) => new Mooch(!s.CanMooch && s.CanMooch2, why);

    private FishInfo? LastFish(FishingSnapshot s) => s.LastCatch is { } l ? data.Fish(FishingIds.Norm(l)) : null;

    private static FishingAction CastWith(FishingSnapshot s, uint bait, string why) =>
        s.CurrentBait == bait ? new Cast(why) : new ChangeBait(bait, why);

    private sealed record BaitChoice(uint Bait, BaitEval Eval, string Why, string Plan);

    private IReadOnlyList<uint> BaitCandidates(FishingSnapshot s, EvalContext c) =>
        av.AtSpot(c.SpotId).SelectMany(f => f.Baits).Select(b => b.BaitId).Distinct()
            .Where(b => s.Inventory.TryGetValue(b, out var n) && n > 0).ToArray();

    /// <summary>Best bait in the bag by EV/s (null when there is no bait or nothing can bite). Keeps the current bait when within 2 %.</summary>
    private BaitChoice? ChooseBait(FishingSnapshot s, EvalContext c)
    {
        var evals = BaitCandidates(s, c).Select(b => ev.Evaluate(c, b)).Where(e => e.Top != null)
            .OrderByDescending(e => e.EvPerSec).ToList();
        if (evals.Count == 0) return null;
        var best = evals[0];
        var cur = evals.FirstOrDefault(e => e.BaitId == s.CurrentBait);
        if (cur != null && cur.EvPerSec >= best.EvPerSec * 0.98) best = cur;
        var top = best.Top!;
        var yield = best.TopYield;
        var hookTxt = yield > 1 ? $"{top.Points}×{yield}" : $"{top.Points}";
        var what = s.Goal == Goal.MissingFish && !s.IsInFishLog(top.ItemId) ? "most chance of a missing fish"
            : s.Goal == Goal.Leveling ? "most catches and points/sec here" : "best points/sec here";
        var why = $"{FishingIds.BaitName(best.BaitId)}: {what} ({top.Name} {hookTxt}, {best.EvPerSec:0.0}/s)";
        var planText = $"{FishingIds.BaitName(best.BaitId)} → {top.Name}{(yield >= 3 ? " (TH)" : yield == 2 ? " (DH)" : "")}";
        return new BaitChoice(best.BaitId, best, why, planText);
    }

    private Decision? IdenticalCast(FishingSnapshot s)
    {
        if (!st.UseIdenticalCast || !st.UseTripleHook || !s.Spectral || !s.CanIdenticalCast) return null;
        if (!s.UsableActions.Contains(FishingIds.IdenticalCast) || !s.UsableActions.Contains(FishingIds.TripleHook)) return null;
        if (s.SecondsLeftInSpectral < 15 || s.Gp < FishingIds.IdenticalCastGp + FishingIds.TripleHookGp) return null;
        if (LastFish(s) is not { } f || f.Legendary || f.NeedsIntuition || f.TripleHookYield <= 1) return null;
        if (s.Goal == Goal.MissingFish && !s.IsInFishLog(f.ItemId)) return null;
        var value = (f.Points + (s.Goal == Goal.Leveling ? st.LevelingValuePerFish : 0)) * f.TripleHookYield;
        if (s.Goal == Goal.Leveling ? f.TripleHookYield < 3 : value < st.TripleHookMinValue) return null;
        return new Decision(
            new UseFishingAction(FishingIds.IdenticalCast,
                $"Identical Cast: {f.Name} {f.Points}×{f.TripleHookYield} = {value} with a Triple Hook, {s.SecondsLeftInSpectral:0} s of spectral left"),
            $"Identical Cast → {f.Name} (TH)");
    }

    // ------------------------------------------------------------------------------------------------ OnBite

    public HookDecision OnBite(FishingSnapshot s, Tug tug, float secondsSinceCast, uint castBaitOrMoochFish)
    {
        var c = EvalContext.From(s, st);
        var plan = s.IdenticalCastActive ? null : PlanFor(s, c);
        return hooks.Decide(s, c, tug, secondsSinceCast, FishingIds.Norm(castBaitOrMoochFish), plan);
    }

    // ------------------------------------------------------------------------------------------------ ShouldReelIn

    public bool ShouldReelIn(FishingSnapshot s, float secondsSinceCast, uint castBaitOrMoochFish, bool castInSpectral)
    {
        // 5. A spectral current started after this cast: the line is in normal water, recast in the current.
        if (s.Spectral && !castInSpectral) return true;

        // 6. Chasing a specific fish: leave once its bite window has passed.
        var c = EvalContext.From(s, st);
        var bait = FishingIds.Norm(castBaitOrMoochFish);
        var wanted = new List<FishInfo>();
        if (s.Goal == Goal.MissingFish)
            wanted.AddRange(av.Available(c).Where(f => !s.IsInFishLog(f.ItemId)));
        var plan = PlanFor(s, c);
        if (s.IntuitionActive && plan is { Chase: true }) wanted.Add(plan.Target);
        var options = wanted.Select(f => Availability.Option(f, bait)).Where(o => o != null).ToList();
        // The cast belongs to the plan: the step's own fish (an intuition requirement or a mooch source, possibly
        // already logged) must be given its whole bite window too.
        if (plan != null && plan.First.BaitOrFishId == bait && Availability.Option(plan.First.Catch, bait) is { } stepOption)
            options.Add(stepOption);
        if (options.Count == 0) return false;
        float maxEnd = 0;
        foreach (var o in options)
        {
            if (o!.Bite?.Max is not { } m) return false;   // unknown or open-ended window: never give up early
            maxEnd = Math.Max(maxEnd, m);
        }
        return secondsSinceCast > maxEnd + 2f;
    }
}
