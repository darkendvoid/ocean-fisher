using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>Decides how to hook a bite: which fish it probably is (tug + bite time + bait pool), then Hook / DH / TH / let go.</summary>
internal sealed class HookAdvisor
{
    public const float WindowSlack = 1.5f;

    private readonly IFishData data;
    private readonly Availability av;
    private readonly BaitEvaluator ev;
    private readonly StrategySettings st;

    public HookAdvisor(IFishData data, Availability av, BaitEvaluator ev, StrategySettings st)
    {
        this.data = data;
        this.av = av;
        this.ev = ev;
        this.st = st;
    }

    /// <summary>The fish this bite may be, with weights summing to 1. Empty when there is no data at all.</summary>
    public IReadOnlyList<FishProb> Candidates(FishingSnapshot s, EvalContext c, Tug tug, float t, uint castBait)
    {
        if (s.IdenticalCastActive && s.LastCatch is { } last && data.Fish(FishingIds.Norm(last)) is { } same)
            return new[] { new FishProb(same, 1) };

        bool TugOk(FishInfo f) => tug == Tug.Unknown || f.Tug == tug;
        var dist = ev.Distribute(c, castBait).Fish;
        var strict = dist.Where(fp => TugOk(fp.Fish) &&
            (Availability.Option(fp.Fish, castBait)?.Bite?.Contains(t, WindowSlack) ?? true)).ToArray();
        if (strict.Length == 0) strict = dist.Where(fp => TugOk(fp.Fish)).ToArray();
        if (strict.Length == 0)
            strict = av.Available(c).Where(TugOk).Select(f => new FishProb(f, 1)).ToArray();
        var sum = strict.Sum(x => x.P);
        if (strict.Length == 0 || sum <= 0) return Array.Empty<FishProb>();
        return strict.Select(x => x with { P = x.P / sum }).OrderByDescending(x => x.P).ToArray();
    }

    public HookDecision Decide(FishingSnapshot s, EvalContext c, Tug tug, float t, uint castBait, TargetPlan? plan)
    {
        var cand = Candidates(s, c, tug, t, castBait);
        if (cand.Count == 0) return new HookDecision(HookKind.Hook, "Hook: no data for this bite", null);
        var top = cand[0].Fish;
        var likely = (uint?)top.ItemId;
        string Name() => cand.Count > 1 && cand[0].P < 0.9 ? $"{top.Name} likely ({cand[0].P:P0})" : top.Name;

        // The cast was part of a plan: the fish we wanted is a stepping stone or the target, keep it simple.
        if (plan != null && plan.First.BaitOrFishId == castBait &&
            cand.Any(x => x.Fish.ItemId == plan.First.Catch.ItemId && x.P >= 0.3))
            return new HookDecision(HookKind.Hook, $"Hook: {plan.First.Catch.Name} is the next step of the plan ({plan.Text})",
                plan.First.Catch.ItemId);

        var allCaught = cand.All(x => s.IsInFishLog(x.Fish.ItemId));
        if (s.Goal == Goal.MissingFish && allCaught && plan is { Chase: true } && plan.Target.Tug != tug)
        {
            if (s.IntuitionActive && s.IntuitionSecondsLeft < 10)
                return new HookDecision(HookKind.LetGo,
                    $"Let go: {Name()} is not {plan.Target.Name} and intuition has {s.IntuitionSecondsLeft:0} s left", likely);
            return new HookDecision(HookKind.Hook, $"Hook: {Name()} (already logged), free points", likely);
        }
        if (s.Goal == Goal.MissingFish && !s.IsInFishLog(top.ItemId))
            return new HookDecision(HookKind.Hook, $"Hook: {Name()} is missing from the fish log", likely);

        bool Capable(FishInfo f) => !f.Legendary && !f.NeedsIntuition;
        double Per(FishInfo f) => f.Points + (s.Goal == Goal.Leveling ? st.LevelingValuePerFish : 0);

        // Triple Hook: spectral current (or Identical Cast), 700 GP, high enough expected value.
        if (c.CanTripleHook && Capable(top) && top.TripleHookYield > 1)
        {
            var exp = cand.Sum(x => x.P * Per(x.Fish) * (Capable(x.Fish) && x.Fish.TripleHookYield > 1 ? x.Fish.TripleHookYield : 1));
            var share = cand.Where(x => Capable(x.Fish) && x.Fish.TripleHookYield >= 3).Sum(x => x.P);
            if (s.Goal == Goal.Leveling ? share >= 0.5 : exp >= st.TripleHookMinValue)
                return new HookDecision(HookKind.TripleHook,
                    s.Goal == Goal.Leveling
                        ? $"Triple Hook: {Name()} (x{top.TripleHookYield} catches for leveling)"
                        : $"Triple Hook: {Name()} ({top.Points}x{top.TripleHookYield} = {top.Points * top.TripleHookYield}, expected {exp:0} >= {st.TripleHookMinValue})",
                    likely);
        }

        if (c.CanDoubleHook && Capable(top) && top.DoubleHookYield > 1)
        {
            var exp = cand.Sum(x => x.P * Per(x.Fish) * (Capable(x.Fish) && x.Fish.DoubleHookYield > 1 ? x.Fish.DoubleHookYield : 1));
            var share = cand.Where(x => Capable(x.Fish) && x.Fish.DoubleHookYield >= 2).Sum(x => x.P);
            if (s.Goal == Goal.Leveling ? share >= 0.5 : exp >= st.DoubleHookMinValue)
                return new HookDecision(HookKind.DoubleHook,
                    $"Double Hook: {Name()} ({top.Points}x{top.DoubleHookYield}, expected {exp:0})", likely);
        }

        var why = top.Legendary ? $"Hook: {Name()} is legendary, one fish only"
            : top.NeedsIntuition ? $"Hook: {Name()} is an intuition fish, one fish only"
            : $"Hook: {Name()}";
        return new HookDecision(HookKind.Hook, why, likely);
    }
}
