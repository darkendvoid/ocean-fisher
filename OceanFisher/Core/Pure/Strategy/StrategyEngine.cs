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
    private readonly MissionPlanner missions;

    public StrategyEngine(IFishData data, StrategySettings? settings = null)
    {
        this.data = data;
        st = settings ?? new StrategySettings();
        av = new Availability(data);
        ev = new BaitEvaluator(data, av, st);
        paths = new PathFinder(data, ev, st);
        targets = new TargetPlanner(data, av, ev, paths, st);
        hooks = new HookAdvisor(data, av, ev, st);
        missions = new MissionPlanner(data, av, ev);
    }

    // The mission look-ahead only changes with the stop, the missions' progress, the bag and the clock: kept between frames.
    private (int Stop, bool Spectral, bool SpectralDone, int Progress, int Bag, int Tens) outlookKey = (-1, false, false, 0, 0, 0);
    private IReadOnlyDictionary<uint, double> outlook = new Dictionary<uint, double>();
    private IReadOnlyDictionary<uint, double> catchable = new Dictionary<uint, double>();

    /// <summary>The evaluation context of a snapshot, with the chance each open mission can still be finished.</summary>
    private EvalContext Context(FishingSnapshot s)
    {
        var c = EvalContext.From(s, st) with { GpGuard = GpGuard(s) };
        if (!st.UseMissionLookAhead || s.Missions.Count == 0) return c;
        var key = (s.Stop.Index, s.Spectral, s.SpectralDoneThisStop,
            s.Missions.Aggregate(17, (h, m) => unchecked(h * 31 + m.Progress * 101 + (int)m.Id)), s.Inventory.Count(kv => kv.Value > 0), (int)(s.SecondsLeftInZone / 10));
        if (key != outlookKey)
        {
            var look = missions.Look(s);
            outlook = look.ToDictionary(o => o.Mission.Id, o => o.Chance);
            catchable = look.ToDictionary(o => o.Mission.Id, o => o.Catchable);
            outlookKey = key;
        }
        return c with { MissionChances = outlook, MissionCatchable = catchable };
    }

    /// <summary>
    /// Whether the GP is guarded for a missing fish (<see cref="EvalContext.GpGuard"/>): the Missing goal with one still
    /// to be had at this stop, or one at a later stop that would be reached short of a Triple Hook's GP after spending
    /// that much now. Later stops are looked at whatever the goal: the runner hands over Points at a stop with nothing
    /// missing, and the snapshot doesn't say which was chosen.
    /// </summary>
    private bool GpGuard(FishingSnapshot s) =>
        s.Goal == Goal.MissingFish && MissingHere(s) ||
        GpPlanner.GpAtNextStop(s, FishingIds.TripleHookGp) < FishingIds.TripleHookGp && Missing(s, s.LaterStops);

    /// <summary>A missing fish can still be caught at this stop (its current counts until it has gone).</summary>
    private bool MissingHere(FishingSnapshot s) =>
        Missing(s, new[] { s.SpectralDoneThisStop && !s.Spectral ? s.Stop with { SpectralSpotId = s.Stop.MainSpotId } : s.Stop });

    private bool Missing(FishingSnapshot s, IReadOnlyList<StopInfo> stops) =>
        stops.Count > 0 && RouteScorer.MissingOn(stops, data, s.IsInFishLog, b => s.Inventory.TryGetValue(b, out var n) && n > 0) > 0;

    /// <summary>The mission look-ahead in words, for the log: "crabs: 9 more, about 14 to be had (worth 100%)".</summary>
    public string MissionOutlookText(FishingSnapshot s)
    {
        var look = missions.Look(s);
        if (look.Count == 0) return "no open missions";
        return string.Join("; ", look.Select(o =>
            $"{o.Mission.Text}: {o.Need} more, about {o.Catchable:0} to be had (counted at {o.Chance:0%})"));
    }

    private sealed record Decision(FishingAction Action, string Plan, uint? StalledTarget = null);

    // The only state: a chase whose requirements are met but whose intuition never came is given up after 2 casts.
    private (int Stop, uint Spot, uint Target, int Casts) stall;
    private (int Stop, uint Spot) bannedKey;
    private readonly HashSet<uint> banned = new();
    private const int StallCasts = 2;

    private TargetPlan? PlanFor(FishingSnapshot s, EvalContext c, uint? lineOut = null)
    {
        if (bannedKey != (s.Stop.Index, c.SpotId)) return targets.Plan(s, c, null, lineOut);
        return targets.Plan(s, c, banned, lineOut);
    }

    /// <summary>
    /// The debug-log line for a Fisher's Intuition that just started: which fish it is for, how long it lasts, and
    /// whether it is chased, with the planner's own reason when not (the plan is made from the same context as the next
    /// cast's). A fish outside its listed time of day can't bite whatever the intuition says: that is the reason given.
    /// </summary>
    public string IntuitionReport(FishingSnapshot s)
    {
        var context = Context(s);
        var c = WithTrigger(s, context.ForCast(s, ChumAhead(s, context)));
        var plan = PlanFor(s, c);
        var who = new List<string>();
        foreach (var f in av.AtSpot(c.SpotId).Where(f => f.NeedsIntuition && c.IntuitionEarnedFor(f) && Availability.WeatherOk(f, c)))
        {
            string why;
            if (!Availability.TimeOk(f, c.Time)) why = "not chasing it: bites " + RouteScorer.OnlyAt(f);
            else if (plan is { Chase: true } && plan.Target.ItemId == f.ItemId) why = $"chasing it ({TargetPlanner.Via(plan.Path)})";
            else
                why = "not chasing it: " + (targets.Verdicts.TryGetValue(f.ItemId, out var v) ? v
                    : plan is { Chase: true } ? $"{plan.Target.Name} was chosen instead"
                    : "no chase planned");
            who.Add($"{f.Name}: {why}");
        }
        var lasts = s.IntuitionSecondsLeft;
        if (who.Count == 0 && EarnedInEndedCurrent(s) is { } late)
            return $"Fisher's Intuition started ({lasts:0} s): {late}";
        return who.Count == 0
            ? $"Fisher's Intuition started ({lasts:0} s): no intuition fish here matches what was caught"
            : $"Fisher's Intuition started ({lasts:0} s) for {string.Join("; or ", who)}";
    }

    /// <summary>
    /// A fish hooked in the spectral current can land just after it ends, and its intuition then starts in normal water,
    /// where the fish it is for can't bite (Coral Manta at 00:13:24 of 2026-12-22, Seafaring Toad at 00:23:01 of
    /// 2026-12-23): said for the log, or null when that isn't what happened. A fish is named only when what was landed in
    /// the current, before and after its end, meets its whole requirement.
    /// </summary>
    private string? EarnedInEndedCurrent(FishingSnapshot s)
    {
        if (s.Spectral || !s.SpectralDoneThisStop || s.IntuitionEarnedBy is not { } earned) return null;
        var theirs = av.AtSpot(s.Stop.SpectralSpotId)
            .Where(f => f.NeedsIntuition && f.Intuition.Any(r => earned.GetValueOrDefault(r.ItemId) > 0)).ToArray();
        if (theirs.Length == 0) return null;
        var names = theirs.Where(f => f.Intuition.All(r =>
                earned.GetValueOrDefault(r.ItemId) + (s.CaughtInEndedCurrent?.GetValueOrDefault(r.ItemId) ?? 0) >= r.Count))
            .Select(f => f.Name).ToArray();
        return "earned by fish hooked in the current that has just ended; " +
               (names.Length == 0 ? "its fish" : string.Join(" or ", names)) + " bites only in the current";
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
            }
            else stall = (key.Item1, key.Item2, t, 0);
        }
        else stall = default;
        return d.Action;
    }

    /// <summary>
    /// The runner carried out an action this engine chose. Only casts made count toward giving up a stalled chase:
    /// <see cref="NextAction"/> is asked every frame, also while a cast it chose is held back.
    /// </summary>
    public void Issued(FishingAction action)
    {
        if (action is Cast && stall.Target != 0) stall.Casts++;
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

        var core = DecideFishing(s, out var keepStacks, out var urgentGp);
        // Intuition up for the plan's target: each Thaliak's Favor or cordial takes about 1.5 s of it, so only for GP the
        // next cast needs (10:19 of 2026-12-20: three Thaliak's Favors in a row took 3.5 s of Stonescale's 15 s, when one
        // covered its Surface Slap and Chum). What is left waits until the intuition is over.
        if (urgentGp >= 0 && s.Gp >= urgentGp) return core;
        if (GpPlanner.Upkeep(s, st, keepStacks) is { } upkeep) return core with { Action = upkeep };
        return core;
    }

    /// <param name="keepStacks">Angler's Art Thaliak's Favor must leave: kept for Makeshift Bait when the plan needs it.</param>
    /// <param name="urgentGp">With intuition up for the plan's target, the GP its next cast wants (Surface Slap, Chum); -1 otherwise.</param>
    private Decision DecideFishing(FishingSnapshot s, out int keepStacks, out int urgentGp)
    {
        // A fresh cast is chosen here: an intuition fish whose earliest bite no longer fits the intuition left is out.
        var context = Context(s);
        var c = WithTrigger(s, context.ForCast(s, ChumAhead(s, context)));
        keepStacks = 0;
        urgentGp = -1;

        if (s.IdenticalCastActive)
        {
            // The Triple Hook it is for, on large-sized fish: worth double.
            if (s.Spectral && PrizeCatchForPoints(s, s.CurrentBait, true) is { } large) return large;
            return new Decision(new Cast("Identical Cast active: same bait, next catch is the last fish"),
                "Identical Cast → " + (LastFish(s)?.Name ?? "last catch"));
        }

        var plan = PlanFor(s, c);
        if (plan != null) keepStacks = MoochPlanner.KeepStacks(s, st, plan);
        if (ChumForIntuition(s, plan))
            urgentGp = SlapReserve(s, c, plan) +
                       (st.UseChum && !s.ChumActive && s.UsableActions.Contains(FishingIds.Chum) ? FishingIds.ChumGp : 0);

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

        // 3b. Makeshift Bait (or Prize Catch) before casting for a fish to mooch, so an average-sized catch can be mooched too.
        if (MakeshiftBait(s, c, plan, best) is { } makeshift) return makeshift;

        // 4. Chase / missing target: cast with the bait the plan wants.
        if (plan != null && !plan.First.IsMooch)
        {
            if (Chum(s, c, plan, plan.First.BaitOrFishId) is { } chum) return chum;
            return new Decision(CastWith(s, plan.First.BaitOrFishId, plan.Why), plan.Text,
                plan.Chase && !plan.Building && !s.IntuitionActive ? plan.Target.ItemId : null);
        }

        // 7. Best EV bait.
        if (best == null)
        {
            var any = BaitCandidates(s, c).Count == 0;
            return new Decision(new WaitAction(any ? "Out of bait" : "No fish can bite right now with the baits in the bag"),
                "out of bait");
        }
        if (PrizeCatchForPoints(s, best.Bait, false) is { } prize) return prize;
        if (Chum(s, c, null, best.Bait) is { } spare) return spare;   // not the plan's cast: only for GP that would go to waste
        return new Decision(CastWith(s, best.Bait, best.Why), best.Plan);
    }

    /// <summary>
    /// Before the stop's spectral current: a catch of the zone's trigger fish may start it (<see cref="SpectralTrigger"/>),
    /// so it is worth its chance of doing so times what the current adds over normal water for as long as it would run.
    /// Missing goal with a missing fish in the current (<see cref="TargetPlanner.MissingInCurrent"/>): as much as a
    /// missing fish, since the current is the only way to it.
    /// </summary>
    private EvalContext WithTrigger(FishingSnapshot s, EvalContext c)
    {
        if (!SpectralTrigger.WindowOpen(s, st) || !SpectralTrigger.Available(av, c)) return c;
        var duration = SpectralTrigger.Duration(s);
        if (duration <= 0) return c;
        // In the current the GP at hand (Thaliak's Favor included) goes on multi hooks; normal water keeps a reserve.
        var gp = s.Gp + GpPlanner.ThaliakGp(s, st);
        var spectral = c with
        {
            SpotId = s.Stop.SpectralSpotId, Spectral = true, SecondsLeft = duration, IntuitionActive = false,
            IntuitionEarnedBy = null,
            CanTripleHook = st.UseTripleHook && s.UsableActions.Contains(FishingIds.TripleHook) && gp >= FishingIds.TripleHookGp,
            CanDoubleHook = st.UseDoubleHook && s.UsableActions.Contains(FishingIds.DoubleHook) && gp >= FishingIds.DoubleHookGp,
        };
        if (targets.MissingInCurrent(s, spectral) is { } missing)
            return c with { TriggerValue = BaitEvaluator.MissingValue, TriggerFor = missing };
        var inCurrent = BestRate(s, spectral);
        var normal = BestRate(s, c);
        var gain = Math.Max(0, inCurrent - normal) * duration;
        return gain <= 0 ? c : c with { TriggerValue = SpectralTrigger.Chance * SpectralTrigger.OwnShare * gain };
    }

    /// <summary>Best EV/s with the baits in the bag (0 when nothing can bite).</summary>
    private double BestRate(FishingSnapshot s, EvalContext c) =>
        BaitCandidates(s, c).Select(b => ev.Evaluate(c, b).EvPerSec).DefaultIfEmpty(0).Max();

    /// <summary>
    /// Prize Catch (200 GP) for points, just before a cast of fresh bait (it cancels the chance to mooch): the next fish
    /// hooked comes out large-sized, and a large fish is worth double (stop scores of 2026-12-12/13 match that exactly).
    /// - Spectral current: while the 700 GP of a Triple Hook stays (or with GP the rest of the current can't spend).
    /// - Normal water: GP full, keeping the Triple Hook reserve (it goes before Chum, which only saves seconds).
    /// Not for Leveling (exp counts fish, not size) nor a missing fish's plan (its cast is the plan's, not this one).
    /// </summary>
    /// <param name="identical">The cast is an Identical Cast's (its GP is already spent).</param>
    private Decision? PrizeCatchForPoints(FishingSnapshot s, uint bait, bool identical)
    {
        if (!st.UsePrizeCatch || s.Goal == Goal.Leveling || s.PrizeCatchActive || s.CurrentBait != bait) return null;
        if (!s.UsableActions.Contains(FishingIds.PrizeCatch) || s.Gp < FishingIds.PrizeCatchGp) return null;
        var after = s.Gp - FishingIds.PrizeCatchGp;
        string why;
        if (s.Spectral)
        {
            var keep = st.UseTripleHook && s.UsableActions.Contains(FishingIds.TripleHook) ? FishingIds.TripleHookGp : 0;
            if (after < keep) return null;
            why = $"Prize Catch: the next fish comes large-sized, worth double ({s.Gp}/{s.MaxGp} GP, {after} left for " +
                  (identical ? "the Identical Cast's Triple Hook)" : "a Triple Hook)");
        }
        else
        {
            if (s.Gp < s.MaxGp - ChumFullMargin || after < GpPlanner.Reserve(s, st)) return null;
            why = $"Prize Catch: GP is full ({s.Gp}/{s.MaxGp}), the next fish comes large-sized, worth double";
        }
        return new Decision(new UseFishingAction(FishingIds.PrizeCatch, why), "Prize Catch (points)");
    }

    /// <summary>
    /// Chum (100 GP) just before a cast of fresh bait: the next fish bites 40% sooner. It cancels the chance to mooch
    /// the last catch, so only here, where fresh bait is cast anyway; and only with that bait already on, so the cast
    /// follows at once.
    /// - With intuition up for the plan's target: more tries before it ends (Surface Slap's GP is kept while a fish can be slapped).
    /// - GP full: what it would regenerate is lost otherwise (the Triple Hook reserve is kept).
    /// Bite windows are scaled to match for a cast made under it, so bites are still told apart.
    /// </summary>
    private Decision? Chum(FishingSnapshot s, EvalContext c, TargetPlan? plan, uint bait)
    {
        if (s.CurrentBait != bait || s.ChumActive || !GpPlanner.ChumUsable(s, st, 0)) return null;
        // Surface Slap's GP is kept only while there is a fish to slap: the intuition's casts let every other fish go,
        // so none comes later (02:00 voyage of 2026-12-15: 300 GP asked of Chum held it back for 47 s of Ginkgo Fin's 60).
        if (ChumForIntuition(s, plan) && GpPlanner.ChumUsable(s, st, SlapReserve(s, c, plan)))
            return new Decision(new UseFishingAction(FishingIds.Chum,
                    $"Chum: {plan!.Target.Name}'s intuition has {s.IntuitionSecondsLeft:0} s left, the next fish bites 40% sooner"),
                $"Chum → {plan.Target.Name}");
        var keep = Math.Max(GpPlanner.Reserve(s, st), s.Spectral ? FishingIds.TripleHookGp : 0);
        if (s.Gp >= s.MaxGp - ChumFullMargin && GpPlanner.ChumUsable(s, st, keep))
            return new Decision(new UseFishingAction(FishingIds.Chum, $"Chum: GP is full ({s.Gp}/{s.MaxGp}), the next fish bites 40% sooner"),
                "Chum (GP full)");
        return null;
    }

    /// <summary>
    /// The next cast chosen will be under Chum (it is up, or <see cref="Chum"/> will use it), asked before there is a
    /// plan: between 100 and 300 GP that turns on whether the chase has a Surface Slap still to come.
    /// </summary>
    private bool ChumAhead(FishingSnapshot s, EvalContext c)
    {
        if (s.ChumActive || !GpPlanner.ChumUsable(s, st, 0)) return s.ChumActive;
        if (!s.IntuitionActive || GpPlanner.ChumUsable(s, st, FishingIds.SurfaceSlapGp)) return true;
        return SlapReserve(s, c, PlanFor(s, c.ForCast(s, true))) == 0;
    }

    /// <summary>GP Chum must leave for the plan's Surface Slap (<see cref="GpPlanner.SlapReserve"/>).</summary>
    private int SlapReserve(FishingSnapshot s, EvalContext c, TargetPlan? plan) =>
        plan is { Chase: true, Building: false } ? GpPlanner.SlapReserve(data, ev, st, s, c, plan.Target, plan.Path) : 0;

    /// <summary>Intuition is up for the plan's target (a chase under way, or a missing fish that needs it).</summary>
    private static bool ChumForIntuition(FishingSnapshot s, TargetPlan? plan) =>
        s.IntuitionActive && plan != null && plan.Target.NeedsIntuition && !(plan.Chase && plan.Building);

    /// <summary>GP this close to the maximum counts as full for Chum.</summary>
    private const int ChumFullMargin = 10;

    /// <summary>
    /// With Fisher's Intuition up and a catch that isn't the target, Surface Slap it when it is a likely bite with the
    /// bait about to be cast: it then stops biting, and the target's share of bites grows for the rest of the window.
    /// </summary>
    private Decision? SurfaceSlap(FishingSnapshot s, EvalContext c, TargetPlan? plan)
    {
        if (s.Gp < FishingIds.SurfaceSlapGp || SlapTarget(s, c, plan) is not var (last, p)) return null;
        return new Decision(new UseFishingAction(FishingIds.SurfaceSlap,
                $"Surface Slap {last.Name} ({p:P0} of bites) while going for {plan!.Target.Name}"),
            $"Surface Slap {last.Name}");
    }

    /// <summary>The fish Surface Slap would be used on now, GP allowing (null: none), with its share of bites.</summary>
    private (FishInfo Fish, double Share)? SlapTarget(FishingSnapshot s, EvalContext c, TargetPlan? plan) =>
        plan is { Chase: true, Building: false } ? GpPlanner.SlapTarget(data, ev, s, c, plan.Target, plan.Path) : null;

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

    /// <summary>
    /// Makeshift Bait (5 Angler's Art) just before a cast whose catch is to be mooched. Only a cast started while it
    /// is up counts, and Mooch alone takes large-sized fish only, so without it (or a ready Mooch II) about half of
    /// those catches are lost to the chain.
    /// - A chase or missing-fish plan: whenever an average-sized catch couldn't be mooched otherwise (Mooch II on
    ///   recast or short of GP, or a chain of two mooches or more).
    /// - Plain points: when the bait about to be cast often brings a fish worth mooching, and the stacks are spare
    ///   (8 or more, so a Thaliak's Favor is still left).
    /// </summary>
    private Decision? MakeshiftBait(FishingSnapshot s, EvalContext c, TargetPlan? plan, BaitChoice? best)
    {
        if (s.MakeshiftBaitActive) return null;
        if (plan != null)
        {
            if (!MoochPlanner.PlanWantsMakeshift(s, plan)) return null;
            var source = plan.First.Catch;
            var why = MoochPlanner.MoochIIReady(s)
                ? $"{plan.Path.Steps.Count(x => x.IsMooch)} mooches ahead, Mooch II covers one"
                : s.UsableActions.Contains(FishingIds.MoochII) ? $"Mooch II needs {FishingIds.MoochIIGp} GP" : "Mooch II is recharging";
            if (MoochPlanner.MakeshiftUsable(s, st))
                return new Decision(new UseFishingAction(FishingIds.MakeshiftBait,
                        $"Makeshift Bait: {source.Name} is to be mooched for {plan.Target.Name} and an average-sized one couldn't be ({why})"),
                    $"Makeshift Bait → {TargetPlanner.Via(plan.Path)}");
            // Short of Angler's Art (a stack comes only with a large-sized catch): Prize Catch makes the catch large.
            // A missing fish is worth the GP a Triple Hook would otherwise keep.
            var keep = s.Goal == Goal.MissingFish && !s.IsInFishLog(plan.Target.ItemId) ? 0 : GpPlanner.Reserve(s, st);
            if (MoochPlanner.PrizeCatchUsable(s, st, keep))
                return new Decision(new UseFishingAction(FishingIds.PrizeCatch,
                        $"Prize Catch: {source.Name} is to be mooched for {plan.Target.Name} and an average-sized one couldn't be " +
                        $"({why}, {s.AnglersArtStacks} Angler's Art)"),
                    $"Prize Catch → {TargetPlanner.Via(plan.Path)}");
            return null;
        }
        if (!MoochPlanner.MakeshiftUsable(s, st) || best == null) return null;
        // Spare: 8 or more, so a Thaliak's Favor is still left. Fewer are worth more as GP later: a stack comes only with
        // a large-sized catch, and Thaliak's spends them as soon as GP has room, so they pile up only while GP is full.
        if (s.AnglersArtStacks < FishingIds.MakeshiftBaitStacks + 3) return null;
        // Share of this bait's bites that are fish we'd rather mooch than cast fresh bait after.
        double share = 0;
        FishInfo? worth = null;
        foreach (var fp in best.Eval.Dist.Fish)
        {
            var m = ev.Evaluate(c, fp.Fish.ItemId);
            if (m.Top == null || m.EvPerSec <= best.Eval.EvPerSec) continue;
            share += fp.P;
            if (worth == null || fp.P > best.Eval.Dist.PFish(worth.ItemId)) worth = fp.Fish;
        }
        if (share < MakeshiftMinShare || worth == null) return null;
        return new Decision(new UseFishingAction(FishingIds.MakeshiftBait,
                $"Makeshift Bait: {share:P0} of {FishingIds.BaitName(best.Bait)} bites are worth mooching ({worth.Name}), " +
                $"{s.AnglersArtStacks} Angler's Art spare"),
            "Makeshift Bait → " + best.Plan);
    }

    /// <summary>Points: share of the bait's bites that must be worth mooching before spare stacks go on Makeshift Bait.</summary>
    private const double MakeshiftMinShare = 0.2;

    /// <summary>Seconds an Identical Cast on an intuition requirement must save on average to be worth its GP.</summary>
    private const double IdenticalCastMinSaving = 8;

    private static bool CanMooch(FishingSnapshot s) => MoochPlanner.CanMoochLast(s);

    private static FishingAction MoochAction(FishingSnapshot s, string why) =>
        new Mooch(!MoochPlanner.MoochTakesLast(s) && s.CanMooch2,
            why + (!MoochPlanner.MoochTakesLast(s) && s.CanMooch2 ? " (average-sized: Mooch II)" : ""));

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
            : c.TriggerValue > 0 && SpectralTrigger.IsTrigger(top)
                ? c.TriggerFor is { } missingThere
                    ? $"best for starting the spectral current ({top.Name} may start it; {missingThere.Name}, missing from the fish log, bites in it)"
                    : $"best for starting the spectral current ({top.Name} may start it: worth about {c.TriggerValue:0} more)"
                : s.Goal == Goal.Leveling ? "most catches and points/sec here" : "best points/sec here";
        var why = $"{FishingIds.BaitName(best.BaitId)}: {what} ({top.Name} {hookTxt}, {best.EvPerSec:0.0}/s)";
        var planText = $"{FishingIds.BaitName(best.BaitId)} → {top.Name}{(yield >= 3 ? " (TH)" : yield == 2 ? " (DH)" : "")}";
        return new BaitChoice(best.BaitId, best, why, planText);
    }

    private Decision? IdenticalCast(FishingSnapshot s)
    {
        if (!st.UseIdenticalCast || !st.UseTripleHook || !s.Spectral || !s.CanIdenticalCast) return null;
        if (!s.UsableActions.Contains(FishingIds.IdenticalCast) || !s.UsableActions.Contains(FishingIds.TripleHook)) return null;
        // The Triple Hook's 700 is needed only at the bite: Thaliak's Favor and a cordial (as the settings allow) can put
        // it back after the Identical Cast. Max GP 1032 never holds 350 + 700 at once (22:00 voyage of 2026-12-13: two
        // Coral Seadragon Triple Hooks, no Identical Cast possible).
        if (s.SecondsLeftInSpectral < 15 || s.Gp < FishingIds.IdenticalCastGp ||
            s.Gp + GpPlanner.RestorableGp(s, st) < FishingIds.IdenticalCastGp + FishingIds.TripleHookGp) return null;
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

    public HookDecision OnBite(FishingSnapshot s, Tug tug, float secondsSinceCast, uint castBaitOrMoochFish, float spread = 0)
    {
        var c = Context(s);
        var cast = FishingIds.Norm(castBaitOrMoochFish);
        var plan = s.IdenticalCastActive ? null : PlanFor(s, c, cast);
        return hooks.Decide(s, c, tug, secondsSinceCast, cast, plan, spread);
    }

    // ------------------------------------------------------------------------------------------------ ShouldReelIn

    public bool ShouldReelIn(FishingSnapshot s, float secondsSinceCast, uint castBaitOrMoochFish, bool castInSpectral)
    {
        // 5. A spectral current started after this cast: the line is in normal water, recast in the current.
        if (s.Spectral && !castInSpectral) return true;

        // 6. Chasing a specific fish: leave once its bite window has passed.
        var c = Context(s);
        var bait = FishingIds.Norm(castBaitOrMoochFish);
        var wanted = new List<FishInfo>();
        if (s.Goal == Goal.MissingFish)
            wanted.AddRange(av.Available(c).Where(f => !s.IsInFishLog(f.ItemId)));
        var plan = PlanFor(s, c, bait);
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
