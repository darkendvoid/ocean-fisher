using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>Decides how to hook a bite: which fish it probably is (tug + bite time + bait pool), then Hook / DH / TH / let go.</summary>
internal sealed class HookAdvisor
{
    public const float WindowSlack = 1.5f;

    /// <summary>
    /// A Triple Hook is also worth its GP when what it adds over a plain hook, in the fish's own points, is this share
    /// of <see cref="StrategySettings.TripleHookMinValue"/> (0.6 x 700 = 420, 0.6 points per GP). It takes the fish
    /// that come seven or six at a time (Ghost Shark 78: 610 added, Gugrusaurus 79: 520) and leaves the three at a
    /// time ones of 70-79 points (210, or 320 under Prize Catch) unless the GP would otherwise go unused. Simulated
    /// voyages (2026-12-21) score about the same for 0.45 to 0.6, less at 0.3 or 0.75.
    /// </summary>
    public const double TripleGainShare = 0.6;
    /// <summary>A catch's points on average, large ones (31%) counting double; 2 under Prize Catch.</summary>
    public const double AverageLargeFactor = 1.31;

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
    public IReadOnlyList<FishProb> Candidates(FishingSnapshot s, EvalContext c, Tug tug, float t, uint castBait, float slack = WindowSlack)
    {
        bool TugOk(FishInfo f) => tug == Tug.Unknown || f.Tug == tug;
        // Identical Cast: the next catch is the last fish, but only trust that when the tug agrees.
        if (s.IdenticalCastActive && s.LastCatch is { } last && data.Fish(FishingIds.Norm(last)) is { } same && TugOk(same))
            return new[] { new FishProb(same, 1) };

        var dist = ev.Distribute(c, castBait).Fish;
        // Pool entries of fish that do not list this bait are mislogged samples: ignore them (unless nothing lists it).
        var listed = dist.Where(fp => Availability.Option(fp.Fish, castBait) != null).ToArray();
        if (listed.Length > 0) dist = listed;
        // A fish that does not list the bait does not match; a listed bait without a window matches.
        bool WindowOk(FishInfo f) => Availability.Option(f, castBait) is { } o && (o.Bite == null || o.Bite.Contains(t, slack));
        var strict = dist.Where(fp => TugOk(fp.Fish) && WindowOk(fp.Fish)).ToArray();
        if (strict.Length == 0) strict = dist.Where(fp => TugOk(fp.Fish)).ToArray();
        if (strict.Length == 0)
            strict = av.Available(c).Where(TugOk).Select(f => new FishProb(f, 1)).ToArray();
        var sum = strict.Sum(x => x.P);
        if (strict.Length == 0 || sum <= 0) return Array.Empty<FishProb>();
        return strict.Select(x => x with { P = x.P / sum }).OrderByDescending(x => x.P).ToArray();
    }

    /// <summary>Whether a bite could be this fish: its tug, and its bite window with this bait (when the data has one).</summary>
    private static bool CouldBe(FishInfo f, Tug tug, float t, uint castBait, float slack) =>
        (tug == Tug.Unknown || f.Tug == tug) &&
        (Availability.Option(f, castBait) is not { Bite: { } window } || window.Contains(t, slack));

    private static string TabTug(Tug tug) => tug switch { Tug.Weak => "!", Tug.Strong => "!!", Tug.Ferocious => "!!!", _ => "bite" };

    /// <param name="spread">How far off <paramref name="t"/> may be beyond the usual slack: under Chum the usual time is only
    /// known within a range (<see cref="FishingIds.ChumSpread"/>).</param>
    public HookDecision Decide(FishingSnapshot s, EvalContext c, Tug tug, float t, uint castBait, TargetPlan? plan, float spread = 0)
    {
        var slack = WindowSlack + spread;
        var cand = Candidates(s, c, tug, t, castBait, slack);
        if (cand.Count == 0) return new HookDecision(HookKind.Hook, "Hook: no data for this bite", null);
        var top = cand[0].Fish;
        var likely = (uint?)top.ItemId;
        string Name() => cand.Count > 1 && cand[0].P < 0.9 ? $"{top.Name} likely ({cand[0].P:P0})" : top.Name;

        // Fisher's Intuition is short: a bite that can't be the fish it's for (wrong tug, or outside its bite window) is
        // let go at once. Hooking it costs several seconds and lands a fish we don't want. Unless it can be the fish
        // a mooch chain to the target needs off this cast (Snapping Koban for Glass Dragon, Captain's Pen then
        // Cieldalaes Roosterfish for Akupara): that one is hooked, to be mooched.
        // Only while a cast after the let-go can still bring the target in the intuition left: otherwise the bite is
        // judged like any other (04:00 voyage of 2026-12-17: a Ticinepomis let go for Seafaring Toad, a !!! at 9 s or
        // later, with 3 s of its intuition left).
        if (s.IntuitionActive && plan is { Chase: true, Building: false } && !CouldBe(plan.Target, tug, t, castBait, slack) &&
            RecastFits(s, c, plan))
        {
            var stone = plan.Path.Steps.FirstOrDefault(x => x.BaitOrFishId == castBait &&
                                                             x.Catch.ItemId != plan.Target.ItemId && CouldBe(x.Catch, tug, t, castBait, slack));
            if (stone != null)
                return new HookDecision(HookKind.Hook,
                    $"Hook: {stone.Catch.Name} is the next step of the plan ({plan.Text})", stone.Catch.ItemId);
            // Unless the bite is worth more than the intuition loses while it is landed: a missing fish, or one a
            // mission still needs (08:00 voyage of 2026-12-16: 6 fugu let go for Ginkgo Fin with the third mission 7 short).
            // Only the fish it can be (tug and bite window), never the target: with no such fish its worth is unknown.
            var could = cand.Where(x => x.Fish.ItemId != plan.Target.ItemId && CouldBe(x.Fish, tug, t, castBait, slack)).ToArray();
            var p = could.Sum(x => x.P);
            var worth = p <= 0 ? 0 : could.Sum(x => x.P * ev.Value(c, x.Fish, 1)) / p;
            var cost = ev.Evaluate(c, castBait).EvPerSec * IntuitionLandingSeconds;
            if (worth > cost)
                return new HookDecision(HookKind.Hook,
                    $"Hook: {(could.Length == 1 ? could[0].Fish.Name : Name())} can't be {plan.Target.Name} but is worth about {worth:0}, more than the {cost:0} the intuition loses while it is landed", likely);
            return new HookDecision(HookKind.LetGo,
                $"Let go: {Name()} can't be {plan.Target.Name} ({TabTug(tug)} at {t:0} s) and intuition is running", likely);
        }

        // The cast was part of a plan: the fish we wanted is a stepping stone or the target, keep it simple. Any step
        // this cast was for counts, not only the first: mid-chain the plan starts again from the bait.
        var step = plan?.Path.Steps.FirstOrDefault(x => x.BaitOrFishId == castBait &&
                                                        cand.Any(y => y.Fish.ItemId == x.Catch.ItemId && y.P >= 0.3));
        if (plan != null && step != null)
        {
            if (plan is { Chase: true, Building: true } && DoubleForTwo(s, c, cand, plan.Target, step) is { } both) return both;
            // The last fish an intuition needs, in a spectral current: a Triple (or Double) Hook lands it just the same,
            // with the rest as points. Only the last one, so the requirement is met however the game counts the extras.
            if (plan is { Chase: true, Building: true } && LastOneNeeded(s, plan.Target, step.Catch) &&
                LastOneHook(s, c, plan.Target, cand, castBait, Name(), likely) is { } multi)
                return multi with { Why = $"{multi.Why}; that is the last {step.Catch.Name} {plan.Target.Name} needs" };
            return new HookDecision(HookKind.Hook, $"Hook: {step.Catch.Name} is the next step of the plan ({plan.Text}){IntuitionNote(s, step.Catch)}",
                step.Catch.ItemId);
        }

        // Prize Catch is up for the fish the plan means to mooch, and it ends on the next fish hooked: a bite that can't
        // be that fish (nor the target, nor a missing one) is let go, so it is still up for the right one.
        if (s.PrizeCatchActive && plan is { Path.Steps.Count: >= 2 } && !plan.First.IsMooch && plan.Path.Steps[1].IsMooch &&
            plan.First.BaitOrFishId == castBait && !CouldBe(plan.First.Catch, tug, t, castBait, slack) && !CouldBe(plan.Target, tug, t, castBait, slack) &&
            !(s.Goal == Goal.MissingFish && cand.Any(x => !s.IsInFishLog(x.Fish.ItemId))))
            return new HookDecision(HookKind.LetGo,
                $"Let go: {Name()} can't be {plan.First.Catch.Name} ({TabTug(tug)} at {t:0} s); Prize Catch is kept for it", likely);

        var allCaught = cand.All(x => s.IsInFishLog(x.Fish.ItemId));
        // A bite that can't be the target while its intuition can still bring it was judged above. Here the intuition
        // is over or too short for another cast to bring the target: letting the bite go gains nothing (16:00 voyage of
        // 2026-12-17: a Deep-sea Eel, which Stonescale's next intuition needed, let go with 6 s of a 15 s intuition left).
        if (s.Goal == Goal.MissingFish && allCaught && plan is { Chase: true } && plan.Target.Tug != tug)
            return new HookDecision(HookKind.Hook, $"Hook: {Name()} (already logged), free points", likely);
        if (s.Goal == Goal.MissingFish && !s.IsInFishLog(top.ItemId))
            return new HookDecision(HookKind.Hook, $"Hook: {Name()} is missing from the fish log", likely);

        if (MultiHook(s, c, cand, castBait, Name(), likely) is { } hook) return hook;

        var why = top.Legendary ? $"Hook: {Name()} is legendary, one fish only{IntuitionNote(s, top)}"
            : top.NeedsIntuition ? $"Hook: {Name()} is an intuition fish, one fish only{IntuitionNote(s, top)}"
            : $"Hook: {Name()}";
        return new HookDecision(HookKind.Hook, why, likely);
    }

    /// <summary>Seconds of an intuition a bite costs when landed rather than let go (about 8 s to land, 2 s to let go and recast).</summary>
    public const double IntuitionLandingSeconds = 6;
    /// <summary>From a bite let go to the next line in the water (logs: about 2 s).</summary>
    public const float LetGoSeconds = 2;

    /// <summary>
    /// A cast after letting this bite go can still bring the target in the intuition left. Judged on that cast: a Chum
    /// that is up now belongs to the cast that has just bitten and is used up by it, so the next one needs its own GP
    /// and takes Chum's second first.
    /// </summary>
    private bool RecastFits(FishingSnapshot s, EvalContext c, TargetPlan plan)
    {
        var next = s with { IntuitionSecondsLeft = s.IntuitionSecondsLeft - LetGoSeconds, ChumActive = false };
        var chum = GpPlanner.ChumUsable(next, st, GpPlanner.SlapReserve(data, ev, st, next, c, plan.Target, plan.Path));
        return TargetPlanner.IntuitionLasts(next, plan.Path, null, chum);
    }

    /// <summary>GP left after a multi hook on a requirement fish, for the chase that follows (Mooch II, Surface Slap).</summary>
    private const int KeepForChaseGp = FishingIds.SurfaceSlapGp;

    /// <summary>
    /// The same for a missing target: its intuition wants a Surface Slap, a Chum, and a second Chum for the cast after a
    /// wrong fish is let go.
    /// </summary>
    private const int KeepForMissingChaseGp = FishingIds.SurfaceSlapGp + 2 * FishingIds.ChumGp;

    /// <summary>Share of the bite a requirement fish cast for straight off the bait needs before two are hooked: about half.</summary>
    private const double DoubleForTwoMinShare = 0.45;

    private static bool IsMissing(FishingSnapshot s, FishInfo f) => s.Goal == Goal.MissingFish && !s.IsInFishLog(f.ItemId);

    /// <summary>
    /// Building a missing fish's intuition with two or more of this requirement fish still needed, all of which a Double
    /// Hook lands: one bite does the work of two, where a plain hook and an Identical Cast cost 350 GP and about 8 s more,
    /// and a mooched fish can't be repeated that way at all. Coral Manta (00:11:31 of 2026-12-22, Great Grandmarlin 0/2
    /// mooched) and Akupara (16:03:08, Cieldalaes Roosterfish 0/2) were hooked single with about 1000 GP and their chases
    /// ended at 1/2; the Double Hook at 22:14:39 started Coral Manta's intuition at once.
    /// <para>
    /// The try must not be starved: after a fish straight off the bait, what is left (with what Thaliak's Favor and a
    /// cordial can put back) must still pay a Chum, or the plain hook and Identical Cast are the better use. A mooched
    /// one has no such other way, so the Double Hook's own GP is enough, and the plan's 0.3 of a bite is (the mooch
    /// is cast for nothing else).
    /// </para>
    /// </summary>
    private HookDecision? DoubleForTwo(FishingSnapshot s, EvalContext c, IReadOnlyList<FishProb> cand, FishInfo target, PathStep step)
    {
        if (!c.CanDoubleHook || !IsMissing(s, target) || !Capable(step.Catch)) return null;
        if (target.Intuition.FirstOrDefault(r => r.ItemId == step.Catch.ItemId) is not { } r) return null;
        var have = s.CaughtThisStop.GetValueOrDefault(r.ItemId);
        var need = r.Count - have;
        if (need < 2 || step.Catch.DoubleHookYield < need) return null;
        var share = cand.Where(x => x.Fish.ItemId == r.ItemId).Sum(x => x.P);
        if (!step.IsMooch)
        {
            var chum = st.UseChum && s.UsableActions.Contains(FishingIds.Chum) ? FishingIds.ChumGp : 0;
            if (share < DoubleForTwoMinShare || s.Gp - FishingIds.DoubleHookGp + GpPlanner.RestorableGp(s, st) < chum) return null;
        }
        return new HookDecision(HookKind.DoubleHook,
            $"Double Hook: {step.Catch.Name} ({share:P0} of this bite); {target.Name}'s intuition needs {need} more ({have}/{r.Count})",
            step.Catch.ItemId);
    }

    /// <summary>
    /// The multi hook on the last fish an intuition needs, leaving the GP for what follows. For a missing target that is
    /// <see cref="KeepForMissingChaseGp"/>, counting what Thaliak's Favor gives back (06:19:11 of 2026-12-23: after a Triple
    /// Hook on the last Deep-sea Eel, Stonescale's try had 182 GP left once it had slapped and chummed): a Double Hook when
    /// a Triple Hook would leave too little, else a plain hook.
    /// </summary>
    private HookDecision? LastOneHook(FishingSnapshot s, EvalContext c, FishInfo target, IReadOnlyList<FishProb> cand,
        uint castBait, string name, uint? likely)
    {
        if (!IsMissing(s, target))
            return s.Gp >= FishingIds.TripleHookGp + KeepForChaseGp ? MultiHook(s, c, cand, castBait, name, likely) : null;
        var spendable = s.Gp + GpPlanner.ThaliakGp(s, st) - KeepForMissingChaseGp;
        if (spendable < FishingIds.DoubleHookGp) return null;
        return MultiHook(s, spendable >= FishingIds.TripleHookGp ? c : c with { CanTripleHook = false }, cand, castBait, name, likely);
    }

    /// <summary>The fish just bitten would be the last <paramref name="need"/> that <paramref name="target"/>'s intuition still needs.</summary>
    private static bool LastOneNeeded(FishingSnapshot s, FishInfo target, FishInfo need) =>
        target.Intuition.Any(r => r.ItemId == need.ItemId && r.Count - s.CaughtThisStop.GetValueOrDefault(r.ItemId) == 1);

    /// <summary>For the log, on an intuition fish's bite: how long its intuition has left (it must bite before it ends).</summary>
    private static string IntuitionNote(FishingSnapshot s, FishInfo f) =>
        !f.NeedsIntuition ? "" : s.IntuitionActive ? $" (intuition {s.IntuitionSecondsLeft:0} s left)" : " (intuition over)";

    private static bool Capable(FishInfo f) => !f.Legendary && !f.NeedsIntuition;

    private double Per(FishingSnapshot s, FishInfo f) => f.Points + (s.Goal == Goal.Leveling ? st.LevelingValuePerFish : 0);

    /// <summary>
    /// A fish whose Triple Hook is worth its GP by its own points: points x yield over the minimum, or (unless the GP is
    /// guarded for a missing fish) the gain over a plain hook over <see cref="TripleGainShare"/> of it.
    /// </summary>
    public bool TripleWorthy(EvalContext c, FishInfo f, double per) =>
        f.TripleHookYield > 1 && (per * f.TripleHookYield >= st.TripleHookMinValue ||
                                  !c.GpGuard && GainWorthy(per * AverageLargeFactor * (f.TripleHookYield - 1)));

    private bool GainWorthy(double gain) => gain >= TripleGainShare * st.TripleHookMinValue;

    /// <summary>
    /// Triple Hook (700 GP, high enough expected value; see <see cref="GpPlanner.CanTripleHook"/> for when), else Double
    /// Hook; null for a plain hook. The expected value counts the bonuses a catch advances (missions above all: a
    /// mission fish worth 10 points may be worth hundreds to the mission), and GP that would otherwise go unused is
    /// spent whatever the minimum values say. A Triple Hook is justified by points and missions only, not by the
    /// count bonuses (<see cref="BonusPlanner"/>): they are reached with plain hooks or not at all, most voyages.
    /// </summary>
    private HookDecision? MultiHook(FishingSnapshot s, EvalContext c, IReadOnlyList<FishProb> cand, uint castBait, string name, uint? likely)
    {
        var top = cand[0].Fish;
        double Per(FishInfo f) => this.Per(s, f);
        // Under Prize Catch every fish of this bite comes large-sized, worth double (a Triple Hook's three Charlatan
        // Survivors at 16:02 of 2026-12-20 all came large). Later bites are not under it.
        var large = s.PrizeCatchActive && s.Goal != Goal.Leveling ? 2 : 1;
        double Now(FishInfo f) => Per(f) * large;
        // A bite's worth at the yield the hook would give: points, and the bonuses for the fish a multi hook works on.
        double Worth(FishInfo f, int yield) =>
            Now(f) * yield + (Capable(f) && c.UseBonuses && s.Goal != Goal.Leveling ? BonusPlanner.CatchBonus(data, c, f, yield) : 0);
        // GP that can't be put to a worthy multi hook before it is lost: spent on any multi hook.
        var spare = s.Goal == Goal.Leveling ? 0 : SpareGp(s, c, castBait, Per, Capable);
        // Triple Hook: 700 GP, high enough expected value.
        if (c.CanTripleHook && Capable(top) && top.TripleHookYield > 1)
        {
            int Y(FishInfo f) => Capable(f) && f.TripleHookYield > 1 ? f.TripleHookYield : 1;
            var exp = cand.Sum(x => x.P * Worth(x.Fish, Y(x.Fish)));
            // What justifies it: the fish's own points and the missions.
            var e = BonusPlanner.ExpectedScore(c.Progress);
            var missions = c.UseBonuses && s.Goal != Goal.Leveling
                ? cand.Where(x => Capable(x.Fish)).Sum(x => x.P * BonusPlanner.MissionBonus(data, c, x.Fish, Y(x.Fish), e))
                : 0;
            var value = cand.Sum(x => x.P * Now(x.Fish) * Y(x.Fish)) + missions;
            var gain = cand.Sum(x => x.P * Per(x.Fish) * (s.PrizeCatchActive ? 2 : AverageLargeFactor) * (Y(x.Fish) - 1));
            var byGain = !c.GpGuard && GainWorthy(gain);
            var share = cand.Where(x => Capable(x.Fish) && x.Fish.TripleHookYield >= 3).Sum(x => x.P);
            var unknownShare = cand.Where(x => Capable(x.Fish) && !x.Fish.PointsKnown && x.Fish.TripleHookYield >= 3).Sum(x => x.P);
            var spend = spare >= FishingIds.TripleHookGp && top.TripleHookYield > top.DoubleHookYield;
            // Not the 700 GP a far better bite later in the current would need (Identical Cast is there for this one).
            var keep = !spend && !s.IdenticalCastActive && s.Goal != Goal.Leveling &&
                       Keep(s, c, castBait, exp - cand.Sum(x => x.P * Worth(x.Fish, 1)), FishingIds.TripleHookGp, top, Per, Capable);
            if (!keep && (s.Goal == Goal.Leveling ? share >= 0.5 : value >= st.TripleHookMinValue || byGain || unknownShare >= 0.5 || spend))
                return new HookDecision(HookKind.TripleHook,
                    s.Goal == Goal.Leveling
                        ? $"Triple Hook: {name} (x{top.TripleHookYield} catches for leveling)"
                        : value >= st.TripleHookMinValue
                            ? $"Triple Hook: {name} ({top.Points * large}x{top.TripleHookYield} = {top.Points * large * top.TripleHookYield}{(large > 1 ? " large" : "")}, expected {value:0}{MissionNote(missions)} >= {st.TripleHookMinValue})"
                            : byGain
                                ? $"Triple Hook: {name} ({top.Points * large}x{top.TripleHookYield} = {top.Points * large * top.TripleHookYield}{(large > 1 ? " large" : "")}, adds about {gain:0} points over a plain hook >= {TripleGainShare * st.TripleHookMinValue:0})"
                                : unknownShare >= 0.5
                                    ? $"Triple Hook: {name} (x{top.TripleHookYield}; points not known yet for {unknownShare:P0} of this bite, so it may be worth more than the estimate of {value:0})"
                                    : $"Triple Hook: {name} ({top.Points * large}x{top.TripleHookYield}, expected {value:0}{MissionNote(missions)}; {SpareNote(s, spare)})",
                    likely);
        }

        if (c.CanDoubleHook && Capable(top) && top.DoubleHookYield > 1)
        {
            int Y(FishInfo f) => Capable(f) && f.DoubleHookYield > 1 ? f.DoubleHookYield : 1;
            var exp = cand.Sum(x => x.P * Worth(x.Fish, Y(x.Fish)));
            var bonus = exp - cand.Sum(x => x.P * Now(x.Fish) * Y(x.Fish));
            var share = cand.Where(x => Capable(x.Fish) && x.Fish.DoubleHookYield >= 2).Sum(x => x.P);
            var spend = spare >= FishingIds.DoubleHookGp;
            if (s.Goal == Goal.Leveling ? share >= 0.5 : exp >= st.DoubleHookMinValue || spend)
            {
                // Spare GP already leaves the GP for the Triple Hooks to come.
                if (spend || !Keep(s, c, castBait, exp - cand.Sum(x => x.P * Worth(x.Fish, 1)), FishingIds.DoubleHookGp, top, Per, Capable))
                    return new HookDecision(HookKind.DoubleHook,
                        exp >= st.DoubleHookMinValue || s.Goal == Goal.Leveling
                            ? $"Double Hook: {name} ({top.Points * large}x{top.DoubleHookYield}, expected {exp:0}{BonusNote(bonus)})"
                            : $"Double Hook: {name} ({top.Points * large}x{top.DoubleHookYield}, expected {exp:0}{BonusNote(bonus)}; {SpareNote(s, spare)})",
                        likely);
            }
        }
        return null;
    }

    private static string MissionNote(double missions) => missions >= 1 ? $", {missions:0} of it from missions" : "";

    private static string BonusNote(double bonus) => bonus >= 1 ? $", {bonus:0} of it from missions and bonuses" : "";

    private static string SpareNote(FishingSnapshot s, double spare) =>
        s.Spectral || s.IdenticalCastActive
            ? $"about {spare:0} GP would go unused by the end of the current, {s.SecondsLeftInSpectral:0} s away"
            : s.LaterStops.Count == 0
                ? $"about {spare:0} GP would go unused by the end of the voyage, {s.SecondsLeftInZone:0} s away"
                : $"about {spare:0} GP would go past the maximum before the next stop";

    /// <summary>
    /// GP that can't be put to better use before it is lost, less what the worthy multi hooks still to come (expected
    /// value over the minimum) are likely to spend. The minimum values are for scarce GP.
    /// <list type="bullet">
    /// <item>In a spectral current: the GP held, plus Thaliak's Favor and regeneration until the current ends (One River
    /// voyage of 2026-12-13: single hooks at full GP in both currents, one ended with 864 GP and 10 Angler's Art unspent).</item>
    /// <item>After this stop's current, at the last stop: the same until the voyage ends (10:00 voyage of 2026-12-16: 1024
    /// GP held through the last two minutes).</item>
    /// <item>After this stop's current at an earlier stop: what would regenerate past the maximum before the next stop.</item>
    /// </list>
    /// </summary>
    private double SpareGp(FishingSnapshot s, EvalContext c, uint castBait, Func<FishInfo, double> per, Func<FishInfo, bool> capable)
    {
        double left, gp;
        if (s.Spectral)
        {
            left = s.SecondsLeftInSpectral;
            if (left <= 0) return 0;
            gp = s.Gp + GpPlanner.ThaliakGp(s, st) + FishingIds.GpRegenPerSecond * left;
        }
        else if (GpPlanner.NoCurrentLeft(s))
        {
            left = Math.Max(0, s.SecondsLeftInZone);
            gp = s.LaterStops.Count == 0
                ? s.Gp + GpPlanner.ThaliakGp(s, st) + FishingIds.GpRegenPerSecond * left
                : s.Gp + FishingIds.GpRegenPerSecond * (left + GpPlanner.SecondsBetweenStops) - s.MaxGp;
            if (gp <= 0) return 0;
        }
        else return 0;
        var tripleOk = st.UseTripleHook && s.UsableActions.Contains(FishingIds.TripleHook);
        var doubleOk = st.UseDoubleHook && s.UsableActions.Contains(FishingIds.DoubleHook);
        double perCast = 0;
        foreach (var x in ev.Distribute(c, castBait).Fish)
        {
            var f = x.Fish;
            if (!capable(f)) continue;
            if (tripleOk && TripleWorthy(c, f, per(f))) perCast += x.P * FishingIds.TripleHookGp;
            else if (doubleOk && f.DoubleHookYield > 1 && per(f) * f.DoubleHookYield >= st.DoubleHookMinValue) perCast += x.P * FishingIds.DoubleHookGp;
        }
        // The casts after this one.
        var cycle = Math.Max(5.0, ev.Evaluate(c, castBait).AvgCycle);
        var castsAfter = Math.Max(0, (left - 5) / cycle);
        return gp - castsAfter * perCast;
    }

    /// <summary>
    /// Whether to keep the GP from this multi hook (<see cref="KeepForTripleHook"/>): for the big fish (points x yield
    /// over the minimum), and, when the fish bitten is not itself worth a Triple Hook, also for those worth one by their
    /// gain (Ghost Shark against a Double Hook on a Heavenskey). The big ones are weighed on their own first, so that the
    /// more common lesser ones don't water down what a Funnel Shark is worth waiting for.
    /// </summary>
    private bool Keep(FishingSnapshot s, EvalContext c, uint castBait, double gain, int cost, FishInfo bitten,
        Func<FishInfo, double> per, Func<FishInfo, bool> capable) =>
        KeepForTripleHook(s, c, castBait, gain, cost, per, capable,
            f => per(f) * f.TripleHookYield >= st.TripleHookMinValue) ||
        !TripleWorthy(c, bitten, per(bitten)) &&
        KeepForTripleHook(s, c, castBait, gain, cost, per, capable, f => TripleWorthy(c, f, per(f)));

    /// <summary>
    /// In a spectral current a Double Hook (or a Triple Hook on a lesser fish) spends GP a far better multi hook may need later: a fish worth a Triple Hook
    /// (<paramref name="waitFor"/>, such as Mopbeard 198 x 7) bites now and then. Keep the GP when what it is worth
    /// to that bite over the rest of the current is more than this Double Hook's gain. The GP counts what regenerates
    /// and what Thaliak's Favor (and a cordial) can put back: under 700 now can still be a Triple Hook later, and the 400
    /// spent now can still leave a Double Hook for it.
    /// <para>
    /// 16:20 of 2026-12-20, Northern Strait of Merlthor's current: a Double Hook on Coccosteus (79) at 490 GP, then two
    /// Mopbeards hooked single with 90 GP; in all our logs 14 such fish were hooked single in currents against 6 multi
    /// hooked, nearly all of them just after GP went on Double Hooks or Prize Catch for lesser fish.
    /// </para>
    /// </summary>
    /// <param name="gain">What the multi hook about to be used adds over a plain hook.</param>
    /// <param name="cost">Its GP: a Double Hook's 400, or a Triple Hook's 700 on a lesser fish.</param>
    private bool KeepForTripleHook(FishingSnapshot s, EvalContext c, uint castBait, double gain, int cost,
        Func<FishInfo, double> per, Func<FishInfo, bool> capable, Func<FishInfo, bool> waitFor)
    {
        if (!st.UseTripleHook || !(s.Spectral || s.IdenticalCastActive) || !s.UsableActions.Contains(FishingIds.TripleHook)) return false;
        var left = s.SecondsLeftInSpectral - 5;
        if (left < 15) return false;
        // Thaliak's Favor (and a cordial, when allowed) put back what the Double Hook takes at once (stop 2 of the One
        // River voyage of 2026-12-13 kept 1032 GP with 10 Angler's Art).
        var restorable = GpPlanner.RestorableGp(s, st);
        if (s.Gp + restorable - cost >= FishingIds.TripleHookGp) return false;
        var pool = ev.Distribute(c, castBait).Fish;
        double share = 0, thGain = 0, dhGainLater = 0;
        foreach (var x in pool)
        {
            var f = x.Fish;
            if (!capable(f) || f.TripleHookYield <= 1) continue;
            var worthy = s.Goal == Goal.Leveling ? f.TripleHookYield >= 3 : waitFor(f);
            if (!worthy) continue;
            share += x.P;
            thGain += x.P * per(f) * (f.TripleHookYield - 1);
            dhGainLater += x.P * per(f) * (Math.Max(1, f.DoubleHookYield) - 1);
        }
        if (share < 0.05) return false;
        thGain /= share;
        dhGainLater /= share;
        var cycle = Math.Max(5.0, ev.Evaluate(c, castBait).AvgCycle);
        var miss = 1 - Math.Min(share, 0.95);
        // Worth of holding gp for such a bite: the chance it comes once the GP for the hook is there, times its gain.
        double Hold(double gp)
        {
            double Chance(int cost)
            {
                var wait = Math.Max(0, cost - gp) / FishingIds.GpRegenPerSecond;
                var casts = (left - wait) / cycle;
                return casts <= 0 ? 0 : 1 - Math.Pow(miss, casts);
            }
            return Math.Max(Chance(FishingIds.TripleHookGp) * thGain, Chance(FishingIds.DoubleHookGp) * dhGainLater);
        }
        var gpNow = s.Gp + restorable;
        return Hold(gpNow) - Hold(gpNow - cost) > Math.Max(0, gain);
    }
}
